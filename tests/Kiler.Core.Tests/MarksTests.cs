using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kiler.Storage;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Win32.SafeHandles;

namespace Kiler.Core.Tests;

/// <summary>
/// The marks of an admin (M4.18a, the decision "The marks" in <c>docs/tasks/M4.md</c>), each from a file made for it: by the
/// seal, by the owner and by a change outside Kiler; none for a session that is not an admin's; only those by the seal without
/// the owners; none by the owner for a file that this Kiler wrote until the next load reads it back; and a write back of the
/// admin is not marked for its author, but still when the version written back is not sealed (the M4.16c security review).
/// The layer reads each file with the owner that the test sets at the load (<see cref="LayerOwner"/>).
/// </summary>
public sealed class MarksTests : IDisposable
{
    private const string Admin = "demo.admin";
    private const string Reader = "demo.reader";
    private const string Other = "demo.other";
    private const string Editor = "demo.editor";

    /// <summary>Made-up SID strings of the owners, which <see cref="FakeOwners"/> makes accounts.</summary>
    private const string AdminSid = "S-1-5-21-1-2-3-1001";
    private const string ReaderSid = "S-1-5-21-1-2-3-1002";
    private const string OtherSid = "S-1-5-21-1-2-3-1003";
    private const string ForgedSid = "S-1-5-21-1-2-3-1004";
    private const string SelfmadeSid = "S-1-5-21-1-2-3-1005";
    private const string EditorSid = "S-1-5-21-1-2-3-1006";

    /// <summary>A group, <c>BUILTIN\Administrators</c>, which gives no account.</summary>
    private const string GroupSid = "S-1-5-32-544";

    private const string RecordId = "k3x9q2mf";
    private const string TrashedId = "m4y8r1nd";
    private const string StashId = "a1b2c3d4";

    private static readonly Authorship Authors = new(Admin, new DateTime(2026, 9, 30, 8, 10, 0, DateTimeKind.Utc), Admin, new DateTime(2026, 10, 21, 11, 32, 0, DateTimeKind.Utc));

    private readonly TestKiler _kiler = new(top: 3);
    private readonly LayerOwner _layer = new();
    private readonly FakeOwners _owners = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly TestData _data;
    private DataCopy? _copy;

    public MarksTests() => _data = new TestData(_layer);

    /// <summary>The whole files of the team that the admin seal covers with their version.</summary>
    public enum Part
    {
        Levels,
        Settings,
        Template,
    }

    /// <summary>How someone who can write the share changes a whole file, as in <see cref="PutBackTests"/>.</summary>
    public enum Change
    {
        EditedInPlace,
        OlderSealedVersion,
        NewerNotSealed,
        Damaged,
        Gone,
    }

    /// <summary>The local copy of the admin's Kiler, on the fake clock, so a change outside Kiler is reported.</summary>
    private DataCopy Copy => _copy ?? throw new InvalidOperationException("The test made no team.");

    public void Dispose()
    {
        _data.Dispose();
        _kiler.Dispose();
    }

    [Fact]
    public void ASealedTeam_ThatItsAdminWrote_WithAUserFileThatItsUserWrote_HasNoAlerts()
    {
        var team = SealedTeam();
        using var admin = SignInAs(team.Files, Admin);

        var marks = MarksOf(team, admin);

        Assert.Empty(marks.Alerts(RecordSet.Empty));
        Assert.Empty(marks.OfUser(Admin));
        Assert.Empty(marks.OfUser(Reader));
        Assert.Empty(marks.OfUser("demo.nobody"));
    }

    /// <summary>
    /// A user file not sealed, damaged, written by someone who is neither its user nor an admin now, or whose owner is a group
    /// or cannot be read; without the owners (a start with <c>--account</c>), only the marks by the seal stay.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AUserFile_IsMarked_ByItsSeal_AndWhileTheOwnersAreKnown_ByItsOwner(bool known)
    {
        var team = SealedTeam();
        AddUser(team, "demo.forged", ForgedSid, _kiler.User("demo.forged", level: 3, canEdit: true).ToContent());
        AddUser(team, "demo.copied", OtherSid, _kiler.User("demo.copied", level: 1, seal: true).ToContent());
        AddUser(team, "demo.grouped", GroupSid, _kiler.User("demo.grouped", level: 1, seal: true).ToContent());
        AddUser(team, "demo.nobody", null, _kiler.User("demo.nobody", level: 1, seal: true).ToContent());
        _layer.Owner = AdminSid;
        File.WriteAllText(Path.Combine(_data.Folder, "users", "demo.broken.json"), "{", Encoding.UTF8);
        team.Follow(Copy.Load());
        using var admin = SignInAs(team.Files, Admin);
        _owners.Known = known;

        var marks = MarksOf(team, admin);

        var broken = Assert.Single(marks.OfUser("demo.broken"));
        Assert.Equal(MarkReason.Invalid, broken.Reason);
        Assert.Equal(team.Files.Users["demo.broken"].Invalid, broken.Invalid);
        AssertMarks(marks.OfUser("demo.forged"), new Mark(MarkReason.NotSealed));
        AssertMarks(marks.OfUser("demo.copied"), known ? [new Mark(MarkReason.OwnerNotAllowed, Owner: Other)] : []);
        AssertMarks(marks.OfUser("demo.grouped"), known ? [new Mark(MarkReason.OwnerUnknown)] : []);
        AssertMarks(marks.OfUser("demo.nobody"), known ? [new Mark(MarkReason.OwnerUnknown)] : []);
        Assert.Empty(marks.OfUser(Reader));
        string[] expected = known ? ["demo.broken", "demo.copied", "demo.forged", "demo.grouped", "demo.nobody"] : ["demo.broken", "demo.forged"];
        var alerts = marks.Alerts(RecordSet.Empty);
        Assert.Equal(expected, alerts.Select(alert => alert.Id));
        Assert.All(alerts, alert => Assert.Equal((MarkedFile.User, false, (SealedVersion?)null), (alert.File, alert.InTrash, alert.Sealed)));
        string?[] names = [null, .. expected.Skip(1).Select(account => $"Demo {account}")];
        Assert.Equal(names, alerts.Select(alert => alert.Name));
    }

    /// <summary>
    /// An admin now is a user file whose <c>isAdmin</c> the admin key sealed: a whole file or the file of another user that
    /// someone wrote whose own file says <c>isAdmin</c> without the seal, or a sealed user who is not an admin, is marked for
    /// them, also with a seal that verifies; one whose owner gives no account is marked so; and a user file gone outside Kiler
    /// is an alert without a name (the M4.18a code review).
    /// </summary>
    [Fact]
    public void AnOwnerWhoseFileSaysIsAdminWithoutTheSeal_OrWhoIsNoAdmin_IsMarked_AndAUserFileGoneIsAnAlert()
    {
        var team = SealedTeam();
        AddUser(team, "demo.selfmade", SelfmadeSid, _kiler.User("demo.selfmade", level: 3, canEdit: true, isAdmin: true, adminKey: AdminKeyLock.PublicAndPrivateKey).ToContent());
        AddUser(team, "demo.copied", ReaderSid, _kiler.User("demo.copied", level: 1, seal: true).ToContent());
        AddUser(team, "demo.gone", AdminSid, _kiler.User("demo.gone", level: 1, seal: true).ToContent());
        _layer.Owner = SelfmadeSid;
        Make(Part.Settings, Change.NewerNotSealed);
        team.Follow(Copy.Load());
        _layer.Owner = ReaderSid;
        Rewrite(Part.Levels);
        team.Follow(Copy.Load());
        _layer.Owner = GroupSid;
        Rewrite(Part.Template);
        File.Delete(Path.Combine(_data.Folder, "users", "demo.gone.json"));
        Report(team);
        using var admin = SignInAs(team.Files, Admin);

        var alerts = MarksOf(team, admin).Alerts(RecordSet.Empty);

        Assert.Equal(6, alerts.Length);
        AssertAlert(alerts[0], MarkedFile.Levels, null, null, new SealedVersion(2, OnShare: true), new Mark(MarkReason.OwnerNotAllowed, Owner: Reader));
        AssertAlert(alerts[1], MarkedFile.Settings, null, null, new SealedVersion(2, OnShare: false), new Mark(MarkReason.NotSealed), new Mark(MarkReason.OwnerNotAllowed, Owner: "demo.selfmade"));
        AssertAlert(alerts[2], MarkedFile.User, "demo.copied", "Demo demo.copied", null, new Mark(MarkReason.OwnerNotAllowed, Owner: Reader));
        AssertAlert(alerts[3], MarkedFile.User, "demo.gone", null, null, new Mark(MarkReason.ChangedOutside, Outside: OutsideReason.Gone, LastGood: 1));
        AssertAlert(alerts[4], MarkedFile.User, "demo.selfmade", "Demo demo.selfmade", null, new Mark(MarkReason.NotSealed));
        AssertAlert(alerts[5], MarkedFile.Template, "db", "12", new SealedVersion(2, OnShare: true), new Mark(MarkReason.OwnerUnknown));
    }

    /// <summary>
    /// A session that is not an admin's gets no marks: a guest, a reader, a file that says <c>isAdmin</c> without the seal, and a
    /// sealed admin without the private key.
    /// </summary>
    [Fact]
    public void ASessionThatIsNotAnAdmins_GetsNoMarks()
    {
        var team = SealedTeam();
        AddUser(team, "demo.selfmade", ForgedSid, _kiler.User("demo.selfmade", level: 3, canEdit: true, isAdmin: true, adminKey: AdminKeyLock.PublicAndPrivateKey).ToContent());
        AddUser(team, "demo.keyless", AdminSid, _kiler.User("demo.keyless", level: 3, canEdit: true, isAdmin: true, seal: true).ToContent());

        Assert.Null(Marks.For(null, team.Files, Copy.ToRestore(), _owners));
        foreach (var account in (string[])[Reader, "demo.selfmade", "demo.keyless"])
        {
            using var session = SignInAs(team.Files, account);
            Assert.Null(Marks.For(session, team.Files, Copy.ToRestore(), _owners));
        }
    }

    /// <summary>
    /// <c>levels.json</c>, <c>settings.json</c> or a template changed by someone who is not an admin now: each mark of the
    /// change, and the sealed version 2 that the copy keeps, which Kiler takes, for the put back.
    /// </summary>
    [Theory]
    [MemberData(nameof(EachChange))]
    public void AWholeFileChangedOnTheShare_IsMarked_WithTheSealedVersionThatKilerTakes(Part part, Change change)
    {
        var team = SealedTeam();
        _layer.Owner = OtherSid;
        Make(part, change);
        Report(team);
        using var admin = SignInAs(team.Files, Admin);

        var alert = Assert.Single(MarksOf(team, admin).Alerts(RecordSet.Empty));

        var owner = new Mark(MarkReason.OwnerNotAllowed, Owner: Other);
        Mark[] expected = change switch
        {
            Change.EditedInPlace => [new(MarkReason.NotSealed), owner, Outside(OutsideReason.EditedInPlace)],
            Change.OlderSealedVersion => [new(MarkReason.OlderSealed), owner, Outside(OutsideReason.OutOfOrder)],
            Change.NewerNotSealed => [new(MarkReason.NotSealed), owner],
            Change.Damaged => [new(MarkReason.Invalid, Invalid: alert.Marks[0].Invalid), owner, Outside(OutsideReason.Damaged)],
            _ => [Outside(OutsideReason.Gone)],
        };
        AssertMarks(alert.Marks, expected);
        Assert.Equal((FileOf(part), IdOf(part), false, new SealedVersion(2, OnShare: false)), (alert.File, alert.Id, alert.InTrash, alert.Sealed));
        Assert.Equal(part == Part.Template ? "12" : null, alert.Name);
        if (change == Change.Damaged)
        {
            Assert.NotNull(alert.Marks[0].Invalid);
        }
    }

    /// <summary>
    /// A <c>levels.json</c> gone from the share before the copy reports it (some 30 s after it went) has no mark yet, but Kiler
    /// takes the sealed version of the copy, so it is an alert, for the put back.
    /// </summary>
    [Fact]
    public void AWholeFileGone_BeforeTheCopyReportsIt_IsAnAlert_OfTheSealedVersionThatKilerTakes()
    {
        var team = SealedTeam();
        Make(Part.Levels, Change.Gone);
        team.Follow(Copy.Load());
        using var admin = SignInAs(team.Files, Admin);

        var alert = Assert.Single(MarksOf(team, admin).Alerts(RecordSet.Empty));

        Assert.Equal((MarkedFile.Levels, (string?)null, new SealedVersion(2, OnShare: false)), (alert.File, alert.Id, alert.Sealed));
        Assert.Empty(alert.Marks);
    }

    /// <summary>
    /// A version 3 of <c>levels.json</c> that someone wrote without the seal, edited in place, which the admin writes back: its
    /// owner is the admin, who is not marked as its author, but the version written back is not sealed, so it stays marked; the
    /// same write back read with another owner is marked for it.
    /// </summary>
    [Theory]
    [InlineData(AdminSid)]
    [InlineData(OtherSid)]
    public void AWriteBackOfTheAdmin_IsNotMarkedForItsAuthor_ButStillWhenItIsNotSealed(string owner)
    {
        var team = SealedTeam();
        _layer.Owner = OtherSid;
        Make(Part.Levels, Change.NewerNotSealed);
        team.Follow(Copy.Load());
        Make(Part.Levels, Change.EditedInPlace);
        Report(team);
        var change = team.ChangeOutside(LevelsFile.Key);
        Assert.Equal(3, change?.LastGood);
        using var admin = SignInAs(team.Files, Admin);

        _layer.Owner = owner;
        Assert.Equal(WriteOutcome.Written, team.WriteBack(change!.Value).Outcome);
        team.Follow(Copy.Load());
        team.Reload();

        Assert.Equal((true, owner), (team.Files.Levels!.OwnerRead, team.Files.Levels.Owner));
        var alert = Assert.Single(MarksOf(team, admin).Alerts(RecordSet.Empty));
        Mark[] expected = owner == AdminSid ? [new(MarkReason.NotSealed)] : [new(MarkReason.NotSealed), new(MarkReason.OwnerNotAllowed, Owner: Other)];
        AssertMarks(alert.Marks, expected);
        Assert.Equal(new SealedVersion(2, OnShare: false), alert.Sealed);
    }

    /// <summary>
    /// The user file that an admin action of this Kiler wrote has no mark by the owner until the next load reads its owner back
    /// (core.md, "Calling the layer"); here a group, which is no account.
    /// </summary>
    [Fact]
    public void AFileThatThisKilerWrote_HasNoMarkByTheOwner_UntilTheNextLoadReadsItBack()
    {
        var team = SealedTeam();
        using var admin = SignInAs(team.Files, Admin);
        _layer.Owner = GroupSid;

        Assert.Equal(AdminOutcome.Done, AdminActions.ChangeLevel(admin, team, Reader, 2).Outcome);

        Assert.False(team.Files.Users[Reader].OwnerRead, "The team has an owner of a file that this Kiler wrote.");
        Assert.Empty(MarksOf(team, admin).OfUser(Reader));
        team.Follow(Copy.Load());
        AssertMarks(MarksOf(team, admin).OfUser(Reader), new Mark(MarkReason.OwnerUnknown));
    }

    /// <summary>
    /// A stash edited in place, a record damaged and a record in the trash edited in place are alerts with their change outside
    /// Kiler, in the order of the kinds, a file before its copy in the trash, with the names that the set reads; the damaged
    /// record is also invalid, first (M4.18b), and the record page gives the marks of the alert.
    /// </summary>
    [Fact]
    public void TheStashesAndTheRecords_ChangedOutsideKiler_AreAlerts_InTheirOrder_WithTheirNames()
    {
        var team = SealedTeam();
        _layer.Owner = AdminSid;
        Create(StashFile.KeyOf(StashId), new StashFile(StashId, "Payments", Authors).ToContent());
        Create(RecordFile.KeyOf(RecordId), Record(RecordId, "Payments database").ToContent());
        Create(RecordFile.KeyOf(TrashedId), Record(TrashedId, "Old database").ToContent());
        Assert.Equal(WriteOutcome.Deleted, _data.Copy.Delete(RecordFile.KeyOf(TrashedId), 1).Outcome);
        team.Follow(Copy.Load());
        EditInPlace(Path.Combine(_data.Folder, "stashes", $"{StashId}.json"), content => content["name"] = "Payments 2", TimeSpan.FromMinutes(1));
        File.WriteAllText(Path.Combine(_data.Folder, "records", $"{RecordId}.json"), "{", Encoding.UTF8);
        EditInPlace(Path.Combine(_data.Folder, "trash", "records", $"{TrashedId}.json"), content => content["tags"] = new JsonArray("old"), TimeSpan.FromMinutes(1));
        Report(team);
        using var admin = SignInAs(team.Files, Admin);
        using var current = new CurrentSession();
        using var records = new Records(Copy, team, current);

        var set = records.Read(admin);
        var marks = MarksOf(team, admin);
        var alerts = marks.Alerts(set);

        (MarkedFile, string?, bool, string?, OutsideReason)[] expected =
        [
            (MarkedFile.Stash, StashId, false, "Payments 2", OutsideReason.EditedInPlace),
            (MarkedFile.Record, RecordId, false, null, OutsideReason.Damaged),
            (MarkedFile.Record, TrashedId, true, "Old database", OutsideReason.EditedInPlace),
        ];
        Assert.Equal(expected, alerts.Select(alert => (alert.File, alert.Id, alert.InTrash, alert.Name, alert.Marks[^1].Outside!.Value)));
        Assert.All(alerts, alert => Assert.Equal((1, (SealedVersion?)null), (alert.Marks[^1].LastGood!.Value, alert.Sealed)));
        Assert.Equal([1, 2, 1], alerts.Select(alert => alert.Marks.Length));
        Assert.Equal(new Mark(MarkReason.Invalid, Invalid: set.Records[RecordId].File.Invalid), alerts[1].Marks[0]);
        AssertMarks(marks.OfRecord(RecordId, set.Records[RecordId]), [.. alerts[1].Marks]);
    }

    /// <summary>
    /// A record or a stash is marked for its owner (M4.18b): one who is not its <c>updatedBy</c> and not an admin now, and,
    /// each a mark of its own, one who is not an editor now, whose user file has no <c>canEdit</c> that the admin key sealed;
    /// an owner that gives no account is unknown. An admin's write back and an editor's own write are not marked. A file that
    /// does not fit is invalid, with no mark for its author, which cannot be read; a record in the trash is marked as one in
    /// its folder. The record page gives the marks of the alert. Without the owners, only the invalid file is marked.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheRecordsAndTheStashes_AreMarkedForAnOwnerWhoIsNotTheirAuthor_OrNotAnEditorNow_AndOneThatDoesNotFitIsInvalid(bool known)
    {
        var team = SealedTeam();
        AddUser(team, Editor, EditorSid, _kiler.User(Editor, level: 1, canEdit: true, seal: true).ToContent());
        AddUser(team, "demo.selfmade", SelfmadeSid, _kiler.User("demo.selfmade", level: 1, canEdit: true).ToContent());
        Load(StashFile.KeyOf(StashId), AdminSid, new StashFile(StashId, "Payments", AuthorsOf(Editor)).ToContent());
        Load(StashFile.KeyOf("b2c3d4e5"), SelfmadeSid, new StashFile("b2c3d4e5", "Reports", AuthorsOf("demo.selfmade")).ToContent());
        Load(RecordFile.KeyOf(RecordId), EditorSid, Record(RecordId, "By the editor", Editor).ToContent());
        Load(RecordFile.KeyOf("p5q6r7s8"), EditorSid, Record("p5q6r7s8", "By the editor for the admin", Admin).ToContent());
        Load(RecordFile.KeyOf("q6r7s8t9"), ReaderSid, Record("q6r7s8t9", "By the reader", Reader).ToContent());
        Load(RecordFile.KeyOf("r7s8t9v0"), ReaderSid, Record("r7s8t9v0", "By the reader for the admin", Admin).ToContent());
        Load(RecordFile.KeyOf("s8t9v0w1"), GroupSid, Record("s8t9v0w1", "By a group", Admin).ToContent());
        var misfit = Record("t9v0w1x2", "Without a name", Admin).ToContent();
        Assert.True(misfit["public"]!.AsObject().Remove("name"), "The record has no name to take out.");
        Load(RecordFile.KeyOf("t9v0w1x2"), ReaderSid, misfit);
        Load(RecordFile.KeyOf("v0w1x2y3"), AdminSid, Record("v0w1x2y3", "Written back by the admin", Reader).ToContent());
        _layer.Owner = ReaderSid;
        Create(RecordFile.KeyOf(TrashedId), Record(TrashedId, "Deleted by the reader", Admin).ToContent());
        Assert.Equal(WriteOutcome.Deleted, _data.Copy.Delete(RecordFile.KeyOf(TrashedId), 1).Outcome);
        Copy.Load();
        using var admin = SignInAs(team.Files, Admin);
        using var current = new CurrentSession();
        using var records = new Records(Copy, team, current);
        var set = records.Read(admin);
        _owners.Known = known;

        var marks = MarksOf(team, admin);
        var alerts = marks.Alerts(set).Where(alert => alert.File is MarkedFile.Stash or MarkedFile.Record).ToList();

        var invalid = new Mark(MarkReason.Invalid, Invalid: set.Records["t9v0w1x2"].File.Invalid);
        Assert.NotNull(invalid.Invalid);
        (MarkedFile, string, bool, Mark[])[] expected = known
            ?
            [
                (MarkedFile.Stash, "b2c3d4e5", false, [new(MarkReason.OwnerNotEditor, Owner: "demo.selfmade")]),
                (MarkedFile.Record, TrashedId, true, [new(MarkReason.OwnerNotAllowed, Owner: Reader), new(MarkReason.OwnerNotEditor, Owner: Reader)]),
                (MarkedFile.Record, "p5q6r7s8", false, [new(MarkReason.OwnerNotAllowed, Owner: Editor)]),
                (MarkedFile.Record, "q6r7s8t9", false, [new(MarkReason.OwnerNotEditor, Owner: Reader)]),
                (MarkedFile.Record, "r7s8t9v0", false, [new(MarkReason.OwnerNotAllowed, Owner: Reader), new(MarkReason.OwnerNotEditor, Owner: Reader)]),
                (MarkedFile.Record, "s8t9v0w1", false, [new(MarkReason.OwnerUnknown)]),
                (MarkedFile.Record, "t9v0w1x2", false, [invalid, new(MarkReason.OwnerNotEditor, Owner: Reader)]),
            ]
            : [(MarkedFile.Record, "t9v0w1x2", false, [invalid])];
        Assert.Equal(
            expected.Select(alert => (alert.Item1, alert.Item2, alert.Item3, string.Join("; ", alert.Item4.Select(mark => mark.ToString())))),
            alerts.Select(alert => (alert.File, alert.Id!, alert.InTrash, string.Join("; ", alert.Marks.Select(mark => mark.ToString())))));
        string?[] names = known ? ["Reports", "Deleted by the reader", "By the editor for the admin", "By the reader", "By the reader for the admin", "By a group", null] : [null];
        Assert.Equal(names, alerts.Select(alert => alert.Name));
        foreach (var (id, view) in set.Records.Where(pair => pair.Value.File.IsValid))
        {
            AssertMarks(marks.OfRecord(id, view), [.. alerts.SingleOrDefault(alert => alert.Id == id && !alert.InTrash)?.Marks ?? []]);
        }
    }

    /// <summary>
    /// An entry of the audit is marked when the owner of its file is not its account (M4.18b), an admin too, named, as only the
    /// Kiler of that account appends to it; and when the owner gives no account or cannot be read. <see cref="Audit.Read"/>
    /// gives the owner of the file with each entry. Without the owners, no mark.
    /// </summary>
    [Theory]
    [InlineData(ReaderSid, true, null, null)]
    [InlineData(OtherSid, true, MarkReason.OwnerNotAllowed, Other)]
    [InlineData(AdminSid, true, MarkReason.OwnerNotAllowed, Admin)]
    [InlineData(GroupSid, true, MarkReason.OwnerUnknown, null)]
    [InlineData(null, true, MarkReason.OwnerUnknown, null)]
    [InlineData(OtherSid, false, null, null)]
    public void AnEntryOfTheAudit_IsMarked_WhenTheOwnerOfItsFileIsNotItsAccount(string? owner, bool known, MarkReason? reason, string? named)
    {
        var team = SealedTeam();
        using var admin = SignInAs(team.Files, Admin);
        var at = new DateTime(2026, 10, 31, 10, 0, 0, DateTimeKind.Utc);
        var line = Audit.LineOf(new AuditEntry(at, Reader, RecordId, "Payments database", "password", SecretUse.Show, 3));
        Assert.Equal(WriteOutcome.Written, Copy.AppendAudit(DateOnly.FromDateTime(at), Reader, line));
        _layer.Owner = owner;
        _owners.Known = known;

        var entry = Assert.Single(Audit.Read(Copy, at.Date, at.Date.AddDays(1)).Entries);

        Assert.Equal((Reader, owner), (entry.Account, entry.Owner));
        AssertMarks(MarksOf(team, admin).OfAudit(entry), reason is { } expected ? [new Mark(expected, Owner: named)] : []);
    }

    public static TheoryData<Part, Change> EachChange()
    {
        var data = new TheoryData<Part, Change>();
        foreach (var part in Enum.GetValues<Part>())
        {
            foreach (var change in Enum.GetValues<Change>())
            {
                data.Add(part, change);
            }
        }

        return data;
    }

    private static void AssertMarks(IEnumerable<Mark> actual, params Mark[] expected) => Assert.Equal(expected, actual.ToArray());

    private static void AssertAlert(Alert alert, MarkedFile file, string? id, string? name, SealedVersion? newest, params Mark[] marks)
    {
        Assert.Equal((file, id, name, newest), (alert.File, alert.Id, alert.Name, alert.Sealed));
        AssertMarks(alert.Marks, marks);
    }

    private static Mark Outside(OutsideReason reason) => new(MarkReason.ChangedOutside, Outside: reason, LastGood: 2);

    private static Session SignInAs(TeamFiles files, string account)
    {
        Assert.True(SignIn.TryStart(files, account, TestKiler.Password, out var session, out var refusal), $"The sign-in was refused: {refusal}.");
        return session;
    }

    private static RecordFile Record(string id, string name) => Record(id, name, Authors);

    /// <summary>A record whose <c>updatedBy</c> is <paramref name="updatedBy"/>.</summary>
    private static RecordFile Record(string id, string name, string updatedBy) => Record(id, name, AuthorsOf(updatedBy));

    private static RecordFile Record(string id, string name, Authorship authors) =>
        new(id, "db", authors, [StashId], name, [], new Dictionary<string, FieldValue>(), new Dictionary<int, string>(), new Dictionary<int, IReadOnlyList<string>>());

    /// <summary>The authors of a record or a stash that the admin created and <paramref name="updatedBy"/> changed last.</summary>
    private static Authorship AuthorsOf(string updatedBy) => new(Admin, Authors.CreatedAt, updatedBy, Authors.UpdatedAt);

    private static MarkedFile FileOf(Part part) => part switch
    {
        Part.Levels => MarkedFile.Levels,
        Part.Settings => MarkedFile.Settings,
        _ => MarkedFile.Template,
    };

    private static string? IdOf(Part part) => part == Part.Template ? "db" : null;

    private static DocumentKey KeyOf(Part part) => part switch
    {
        Part.Levels => LevelsFile.Key,
        Part.Settings => SettingsFile.Key,
        _ => TemplateFile.KeyOf("db"),
    };

    /// <summary>Writes <paramref name="mark"/> into the content of a file of <paramref name="part"/>, as a hand edit.</summary>
    private static void Mark(Part part, JsonObject content, string mark)
    {
        switch (part)
        {
            case Part.Levels:
                content["levels"]![3]!["name"] = mark;
                break;
            case Part.Settings:
                content["autoLockMinutes"] = int.Parse(mark, System.Globalization.CultureInfo.InvariantCulture);
                break;
            default:
                content["name"] = mark;
                break;
        }
    }

    /// <summary>Writes <paramref name="edit"/> into the file at <paramref name="path"/> in place, at its version, its write time <paramref name="after"/> its creation.</summary>
    private static void EditInPlace(string path, Action<JsonObject> edit, TimeSpan after)
    {
        var content = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)));
        edit(content);
        File.WriteAllText(path, content.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, File.GetCreationTimeUtc(path).Add(after));
    }

    /// <summary>
    /// A data folder whose <c>levels.json</c>, <c>settings.json</c> and template <c>db</c> the admin wrote at version 2, each
    /// version sealed (marks "11" and "12"), with the admin's user file, and a team over a copy that has seen them; then the
    /// file of a reader, which the reader wrote.
    /// </summary>
    private Team SealedTeam()
    {
        _layer.Owner = AdminSid;
        Create(LevelsFile.Key, _kiler.Levels.ToContent());
        Create(SettingsFile.Key, Content(Part.Settings, "11", sealedFor: 1));
        Create(TemplateFile.KeyOf("db"), Content(Part.Template, "11", sealedFor: 1));
        foreach (var part in Enum.GetValues<Part>())
        {
            Assert.Equal(WriteOutcome.Written, _data.Copy.Replace(KeyOf(part), 1, Content(part, "12", sealedFor: 2)).Outcome);
        }

        Create(UserFile.KeyOf(Admin), _kiler.User(Admin, level: 3, canEdit: true, isAdmin: true, adminKey: AdminKeyLock.PublicAndPrivateKey, seal: true).ToContent());
        _copy = _data.OpenCopy(_time);
        _copy.Load();
        var team = new Team(_copy);
        AddUser(team, Reader, ReaderSid, _kiler.User(Reader, level: 1, seal: true).ToContent());
        return team;
    }

    /// <summary>A user file that <paramref name="owner"/> wrote, which the team follows.</summary>
    private void AddUser(Team team, string account, string? owner, JsonObject content)
    {
        _layer.Owner = owner;
        Create(UserFile.KeyOf(account), content);
        team.Follow(Copy.Load());
    }

    private void Create(DocumentKey key, JsonObject content) => Assert.Equal(WriteOutcome.Written, _data.Copy.Create(key, content).Outcome);

    /// <summary>A file that <paramref name="owner"/> wrote, which the copy of the team loads, as the records read it from the copy.</summary>
    private void Load(DocumentKey key, string? owner, JsonObject content)
    {
        _layer.Owner = owner;
        Create(key, content);
        Copy.Load();
    }

    /// <summary>The marks of <paramref name="admin"/> over the files of <paramref name="team"/> and the changes that the copy lists.</summary>
    private Marks MarksOf(Team team, Session admin) =>
        Marks.For(admin, team.Files, Copy.ToRestore(), _owners) ?? throw new InvalidOperationException("The session is not an admin's.");

    /// <summary>The team follows a load, and another 31 s later, so the copy has reported a change outside Kiler that waits to settle.</summary>
    private void Report(Team team)
    {
        team.Follow(Copy.Load());
        _time.Advance(TimeSpan.FromSeconds(31));
        team.Follow(Copy.Load());
    }

    /// <summary>Changes the file of <paramref name="part"/> on the share, at its version 2, outside the copy of the team.</summary>
    private void Make(Part part, Change change)
    {
        var path = PathOf(part);
        switch (change)
        {
            case Change.EditedInPlace:
                EditInPlace(path, content => Mark(part, content, "98"), TimeSpan.FromMinutes(1));
                break;
            case Change.OlderSealedVersion:
                string[] folder = part switch
                {
                    Part.Levels => ["levels"],
                    Part.Settings => ["settings"],
                    _ => ["templates", "db"],
                };
                var older = File.ReadAllBytes(Path.Combine([_data.Folder, "history", .. folder, "v1.json"]));
                File.Delete(path);
                File.WriteAllBytes(path, older);
                File.SetCreationTimeUtc(path, File.GetLastWriteTimeUtc(path));
                break;
            case Change.NewerNotSealed:
                var other = _data.OpenCopy();
                other.Load();
                var version = Assert.Single(other.Documents(), document => document.Key == KeyOf(part)).Read.Document!.Version;
                Assert.Equal(WriteOutcome.Written, other.Replace(KeyOf(part), version, Content(part, "99", sealedFor: null)).Outcome);
                break;
            case Change.Damaged:
                File.WriteAllText(path, "{", Encoding.UTF8);
                break;
            case Change.Gone:
                File.Delete(path);
                break;
        }
    }

    /// <summary>Writes the file of <paramref name="part"/> again as a new file with its bytes, as someone who copies it back, so only its owner changes.</summary>
    private void Rewrite(Part part)
    {
        var path = PathOf(part);
        var bytes = File.ReadAllBytes(path);
        File.Delete(path);
        File.WriteAllBytes(path, bytes);
        File.SetCreationTimeUtc(path, File.GetLastWriteTimeUtc(path));
    }

    /// <summary>The content of <paramref name="part"/> with <paramref name="mark"/>, sealed for <paramref name="sealedFor"/> or not.</summary>
    private JsonObject Content(Part part, string mark, int? sealedFor)
    {
        var key = _kiler.AdminKey;
        switch (part)
        {
            case Part.Levels:
                var levels = new LevelsFile([.. _kiler.Levels.Levels.Select(entry => entry.Level == 3 ? entry with { Name = mark } : entry)], _kiler.Levels.Recovery);
                return (sealedFor is { } levelsVersion ? levels.Sealed(key, levelsVersion) : levels).ToContent();
            case Part.Settings:
                var settings = new SettingsFile(guestMode: false, autoLockMinutes: int.Parse(mark, System.Globalization.CultureInfo.InvariantCulture));
                return (sealedFor is { } settingsVersion ? settings.Sealed(key, settingsVersion) : settings).ToContent();
            default:
                var db = InitialTemplates.For(3)[0];
                var template = new TemplateFile("db", mark, db.Icon, db.Fields);
                return (sealedFor is { } templateVersion ? template.Sealed(key, templateVersion) : template).ToContent();
        }
    }

    private string PathOf(Part part) => part switch
    {
        Part.Levels => Path.Combine(_data.Folder, "levels.json"),
        Part.Settings => Path.Combine(_data.Folder, "settings.json"),
        _ => Path.Combine(_data.Folder, "templates", "db.json"),
    };

    /// <summary>The owner that the layer reads for every file that it opens, as the test sets it before a load.</summary>
    private sealed class LayerOwner : IFileOwner
    {
        private volatile string? _owner;

        public string? Owner
        {
            get => _owner;
            set => _owner = value;
        }

        public string? Of(SafeFileHandle file) => _owner;
    }

    /// <summary>The accounts of the made-up owners; none while not <see cref="Known"/>, as with <c>--account</c>.</summary>
    private sealed class FakeOwners : IOwnerAccounts
    {
        public bool Known { get; set; } = true;

        public string? AccountOf(string? owner) => !Known ? null : owner switch
        {
            AdminSid => Admin,
            ReaderSid => Reader,
            OtherSid => Other,
            ForgedSid => "demo.forged",
            SelfmadeSid => "demo.selfmade",
            EditorSid => Editor,
            _ => null,
        };
    }
}
