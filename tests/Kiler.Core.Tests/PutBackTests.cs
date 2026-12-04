using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kiler.Storage;
using Microsoft.Extensions.Time.Testing;

namespace Kiler.Core.Tests;

/// <summary>
/// The put back of the newest sealed version of <c>levels.json</c>, <c>settings.json</c> or a template (M4.16c, decided by the
/// user): a change outside Kiler goes back first, its last good bytes at their version, and when the sealed version is still
/// not on the share, its model is sealed at the version after the one there; so a sign-in, on any copy, then takes it from the
/// share. Each file is at version 3, sealed, its mark "13", when someone changes it.
/// </summary>
public sealed class PutBackTests : IDisposable
{
    private const string Admin = "demo.admin";

    /// <summary>The mark of version 3, the sealed version that is put back.</summary>
    private const string Sealed = "13";

    private readonly TestKiler _kiler = new(top: 3);
    private readonly TestData _data = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private DataCopy? _copy;

    /// <summary>The whole files of the team that the admin seal covers with their version.</summary>
    public enum Part
    {
        Levels,
        Settings,
        Template,
    }

    /// <summary>How someone who can write the share changes a file outside Kiler, as <see cref="SealedFilesTests.Change"/>.</summary>
    public enum Change
    {
        /// <summary>Its file written in place, at its version, with a mark of its own: the seal no longer verifies.</summary>
        EditedInPlace,

        /// <summary>The older sealed version 2 copied from its history over it.</summary>
        OlderSealedVersion,

        /// <summary>A new version written through another copy, as Kiler writes it, without the seal.</summary>
        NewerNotSealed,

        /// <summary>Its file damaged.</summary>
        Damaged,

        /// <summary>Its file deleted outside the trash.</summary>
        Gone,
    }

    /// <summary>The local copy of the admin's Kiler, on the fake clock, so a change outside Kiler is reported.</summary>
    private DataCopy Copy => _copy ?? throw new InvalidOperationException("The test made no team.");

    private string PublicKey => _kiler.AdminKey.PublicKey;

    public void Dispose()
    {
        _data.Dispose();
        _kiler.Dispose();
    }

    /// <summary>
    /// Whatever the change, the put back writes the sealed version 3 on the share: back at version 3 for a change outside Kiler,
    /// as its last good bytes, and sealed at version 5 over a newer version 4 that is not sealed. The team, a copy that never
    /// saw it (a new machine) and the copy that kept it all take it from the share, a second put back writes nothing, and the
    /// rename of a level is no longer refused.
    /// </summary>
    [Theory]
    [MemberData(nameof(EachChange))]
    public void ThePutBack_OfAFileChangedOnTheShare_WritesTheSealedVersion_WhichEveryCopyTakesFromTheShare(Part part, Change change)
    {
        var team = SealedTeam();
        Make(part, change);
        Report(team);
        using var admin = SignInAs(team.Files, Admin);
        Assert.False(Newest(team.Files, part)!.Value.OnShare, "The sealed version is on the share before the put back.");
        var expected = change == Change.NewerNotSealed ? 5 : 3;

        var putBack = PutBack(admin, team, part);

        Assert.Equal((AdminOutcome.Done, expected), (putBack.Outcome, putBack.Version));
        AssertOnShare(team.Files, part, expected);
        var fresh = _data.OpenCopy();
        fresh.Load();
        var freshFiles = new Team(fresh).Files;
        AssertOnShare(freshFiles, part, expected);
        using (var signedIn = SignInAs(freshFiles, Admin))
        {
            AssertTaken(freshFiles, part, signedIn);
        }

        _data.Copy.Load();
        AssertOnShare(new Team(_data.Copy).Files, part, expected);

        var again = PutBack(admin, team, part);
        Assert.Equal((AdminOutcome.Done, expected), (again.Outcome, again.Version));
        Assert.Equal(expected, VersionOnShare(part));
        if (part == Part.Levels)
        {
            Assert.Equal(AdminOutcome.Done, AdminActions.RenameLevel(admin, team, 1, "Staff").Outcome);
        }
    }

    /// <summary>
    /// The sealed version 3 in the history of the copy, under a version 4 that is not sealed, which is then changed outside
    /// Kiler: the put back writes version 4 back first, then the sealed model at version 5 over it, in two writes.
    /// </summary>
    [Theory]
    [InlineData(Part.Levels, Change.EditedInPlace)]
    [InlineData(Part.Levels, Change.OlderSealedVersion)]
    [InlineData(Part.Levels, Change.Damaged)]
    [InlineData(Part.Levels, Change.Gone)]
    [InlineData(Part.Settings, Change.Damaged)]
    [InlineData(Part.Template, Change.Gone)]
    public void ThePutBack_OfAChangeOutsideKilerOverANewerVersionNotSealed_WritesItBack_ThenSealsOverIt(Part part, Change change)
    {
        var team = SealedTeam();
        Make(part, Change.NewerNotSealed);
        team.Follow(Copy.Load());
        Make(part, change);
        Report(team);
        Assert.NotNull(team.ChangeOutside(KeyOf(part)));
        using var admin = SignInAs(team.Files, Admin);

        var putBack = PutBack(admin, team, part);

        Assert.Equal((AdminOutcome.Done, 5), (putBack.Outcome, putBack.Version));
        AssertOnShare(team.Files, part, 5);
        Assert.Null(team.ChangeOutside(KeyOf(part)));
        var fresh = _data.OpenCopy();
        fresh.Load();
        AssertOnShare(new Team(fresh).Files, part, 5);
    }

    /// <summary>
    /// The refusals: a template without a sealed version, or that neither the share nor the copy has, or whose id cannot be
    /// one; a session without the admin key; and a write back while the copy is offline. Nothing is written.
    /// </summary>
    [Fact]
    public void ThePutBack_WithoutASealedVersion_WithoutTheAdminKey_OrOffline_IsRefused_AndWritesNothing()
    {
        Assert.Equal(WriteOutcome.Written, _data.Copy.Create(TemplateFile.KeyOf("note"), Template("note", "Note").ToContent()).Outcome);
        var team = SealedTeam();
        using var admin = SignInAs(team.Files, Admin);

        foreach (var id in (string?[])["note", "nope", "../db", "DB", "", null])
        {
            Assert.Equal(AdminOutcome.NoSealedVersion, AdminActions.PutBackTemplate(admin, team, id).Outcome);
        }

        Assert.Equal(1, team.Files.Templates["note"].Version);
        Assert.Equal(WriteOutcome.Written, _data.Copy.Create(UserFile.KeyOf("demo.reader"), _kiler.User("demo.reader", level: 3, seal: true).ToContent()).Outcome);
        team.Follow(Copy.Load());
        using (var reader = SignInAs(team.Files, "demo.reader"))
        {
            Assert.Equal(AdminOutcome.NoAdminKey, AdminActions.PutBackLevels(reader, team).Outcome);
        }

        Make(Part.Levels, Change.Damaged);
        Report(team);
        var away = $"{_data.Folder}-away";
        Directory.Move(_data.Folder, away);
        Assert.NotNull(Xunit.Record.Exception(() => Copy.Load()));
        Assert.True(Copy.Offline, "The copy is not offline.");
        Assert.Equal(AdminOutcome.Offline, AdminActions.PutBackLevels(admin, team).Outcome);
        Directory.Move(away, _data.Folder);
        Assert.Equal("{", File.ReadAllText(PathOf(Part.Levels)));
    }

    /// <summary>
    /// A file gone that the copy has not reported yet (some 30 s after it went) has no version to write over, and a file put
    /// at the name of a gone one stops its write back: both are a change that the team has not followed, and the page tries
    /// again. The team writes back only the whole files that the seal covers, in their folder.
    /// </summary>
    [Fact]
    public void ThePutBack_OfAGoneFileNotReportedYet_OrWithAFileAtItsName_IsAChange()
    {
        var team = SealedTeam();
        using var admin = SignInAs(team.Files, Admin);
        Make(Part.Template, Change.Gone);
        team.Follow(Copy.Load());
        Assert.Null(team.ChangeOutside(KeyOf(Part.Template)));

        Assert.Equal(AdminOutcome.Changed, AdminActions.PutBackTemplate(admin, team, "db").Outcome);
        Assert.False(File.Exists(PathOf(Part.Template)), "The template gone was written.");

        Make(Part.Levels, Change.Gone);
        Report(team);
        File.WriteAllText(PathOf(Part.Levels), "{", Encoding.UTF8);

        Assert.Equal(AdminOutcome.Changed, AdminActions.PutBackLevels(admin, team).Outcome);
        Assert.Equal("{", File.ReadAllText(PathOf(Part.Levels)));
        Assert.Throws<ArgumentException>(() => team.WriteBack(new OutsideChange(UserFile.KeyOf(Admin), InTrash: false, OutsideReason.Gone, 1)));
        Assert.Throws<ArgumentException>(() => team.WriteBack(new OutsideChange(LevelsFile.Key, InTrash: true, OutsideReason.Gone, 3)));
    }

    /// <summary>
    /// A write back that meets a later version in the history of the share, which another Kiler wrote and this copy did not
    /// see, is refused, and the file stays damaged (<see cref="WriteOutcome.Behind"/>).
    /// </summary>
    [Fact]
    public void ThePutBack_OverVersionsThatTheCopyDidNotSee_IsBehind_AndWritesNothing()
    {
        var team = SealedTeam();
        var other = _data.OpenCopy();
        other.Load();
        Assert.Equal(WriteOutcome.Written, other.Replace(LevelsFile.Key, 3, Content(Part.Levels, "14", sealedFor: null)).Outcome);
        Assert.Equal(WriteOutcome.Written, other.Replace(LevelsFile.Key, 4, Content(Part.Levels, "15", sealedFor: null)).Outcome);
        Make(Part.Levels, Change.Damaged);
        Report(team);
        using var admin = SignInAs(team.Files, Admin);

        Assert.Equal(AdminOutcome.Behind, AdminActions.PutBackLevels(admin, team).Outcome);

        Assert.Equal("{", File.ReadAllText(PathOf(Part.Levels)));
    }

    /// <summary>
    /// A file on the share below the sealed version that the copy keeps, without a change outside Kiler, as after the copy
    /// forgot one: a write makes only the version after the one there, which would stay below it, so it is refused.
    /// </summary>
    [Fact]
    public void ThePutBack_OverAFileBelowTheSealedVersion_WithoutAChangeOutsideKiler_IsRefused()
    {
        var team = SealedTeam();
        Assert.Equal(WriteOutcome.Written, Copy.Replace(LevelsFile.Key, 3, Content(Part.Levels, "14", sealedFor: null)).Outcome);
        Assert.Equal(WriteOutcome.Written, Copy.Replace(LevelsFile.Key, 4, Content(Part.Levels, "15", sealedFor: null)).Outcome);
        Make(Part.Levels, Change.OlderSealedVersion);
        Copy.Load();
        Assert.Equal(1, Copy.Forget(Copy.ToRestore()));
        Copy.Load();
        team.Reload();
        using var admin = SignInAs(team.Files, Admin);
        Assert.Equal((3, false), (team.Files.SealedLevels(PublicKey)!.Version, team.Files.SealedLevels(PublicKey)!.OnShare));

        Assert.Equal(AdminOutcome.SealedAbove, AdminActions.PutBackLevels(admin, team).Outcome);

        Assert.Equal(2, VersionOnShare(Part.Levels));
    }

    /// <summary>
    /// The watch raises a load after it has let go of the copy, so a write back can come between the end of the load that
    /// reported the damaged file and the team: that load does not take the place of the write back, which would leave the
    /// team with the older sealed version 2 of the history (M4.16c).
    /// </summary>
    [Fact]
    public void ALoadThatEndedBeforeAWriteBack_DoesNotTakeItsPlace()
    {
        var team = SealedTeam();
        Make(Part.Levels, Change.Damaged);
        var before = Copy.Load();
        var change = team.ChangeOutside(LevelsFile.Key);
        Assert.NotNull(change);

        Assert.Equal(WriteOutcome.Written, team.WriteBack(change.Value).Outcome);
        team.Follow(before);

        Assert.Equal((3, true), (team.Files.SealedLevels(PublicKey)!.Version, team.Files.SealedLevels(PublicKey)!.OnShare));
        Assert.Equal(3, team.Files.Levels!.Version);
    }

    /// <summary>
    /// A file on the share at a version that someone set near the end of the range (the M4.16c security review, decided by the
    /// user): the put back seals at most <see cref="AdminActions.MaxPutBackVersion"/>, and refuses a file at it or above, so no
    /// sealed version stays the newest for good, nor does the seal of the next version overflow.
    /// </summary>
    [Theory]
    [InlineData(AdminActions.MaxPutBackVersion - 1, AdminOutcome.Done)]
    [InlineData(AdminActions.MaxPutBackVersion, AdminOutcome.VersionTooHigh)]
    [InlineData(int.MaxValue, AdminOutcome.VersionTooHigh)]
    public void ThePutBack_OverAVersionNearTheEndOfTheRange_SealsAtMostTheHighestVersionOfAPutBack(int version, AdminOutcome outcome)
    {
        var team = SealedTeam();
        WriteAt(Part.Levels, version, Content(Part.Levels, "99", sealedFor: null));
        team.Follow(Copy.Load());
        Assert.Equal(version, team.Files.Levels!.Version);
        using var admin = SignInAs(team.Files, Admin);

        var putBack = AdminActions.PutBackLevels(admin, team);

        Assert.Equal(outcome, putBack.Outcome);
        Assert.Equal(outcome == AdminOutcome.Done ? AdminActions.MaxPutBackVersion : version, VersionOnShare(Part.Levels));
    }

    /// <summary>A rename of a <c>levels.json</c> sealed at the last version is not written, as no version follows it, rather than overflowing (the M4.16c security review).</summary>
    [Fact]
    public void TheRename_OfALevelsJsonSealedAtTheLastVersion_IsNotWritten()
    {
        var team = SealedTeam();
        WriteAt(Part.Levels, int.MaxValue, Content(Part.Levels, Sealed, sealedFor: int.MaxValue));
        team.Follow(Copy.Load());
        using var admin = SignInAs(team.Files, Admin);
        AssertOnShare(team.Files, Part.Levels, int.MaxValue);

        Assert.Equal(AdminOutcome.NotWritten, AdminActions.RenameLevel(admin, team, 1, "Staff").Outcome);
    }

    /// <summary>
    /// A damage that the first load after a write of this Kiler gives is taken, as the copy lists it then (the M4.16c security
    /// review): the put back writes the version back, rather than answering that the sealed version is on the share.
    /// </summary>
    [Fact]
    public void ADamageThatTheFirstLoadAfterAWriteGives_IsTaken_AndPutBack()
    {
        var team = SealedTeam();
        using var admin = SignInAs(team.Files, Admin);
        Assert.Equal(AdminOutcome.Done, AdminActions.RenameLevel(admin, team, 1, "Staff").Outcome);
        Make(Part.Levels, Change.Damaged);

        team.Follow(Copy.Load());

        Assert.False(team.Files.Levels!.IsValid, "The team kept the version that it wrote over the damage.");
        var putBack = AdminActions.PutBackLevels(admin, team);
        Assert.Equal((AdminOutcome.Done, 4), (putBack.Outcome, putBack.Version));
        Assert.Equal(4, VersionOnShare(Part.Levels));
    }

    /// <summary>
    /// A second edit in place, which a load gave before a write back of the first, is a change that the write back replaced at
    /// the same version: it does not take its place, which would leave the team with the older sealed version 2 of the history
    /// (the M4.16c security review).
    /// </summary>
    [Fact]
    public void ASecondEditInPlace_ThatALoadBeforeAWriteBackGave_DoesNotTakeItsPlace()
    {
        var team = SealedTeam();
        Make(Part.Levels, Change.EditedInPlace);
        Report(team);
        EditInPlace(Part.Levels, "97", TimeSpan.FromMinutes(2));
        var before = Copy.Load();
        Assert.Contains(before.Changed, loaded => loaded.Key == LevelsFile.Key);
        var change = team.ChangeOutside(LevelsFile.Key);
        Assert.NotNull(change);

        Assert.Equal(WriteOutcome.Written, team.WriteBack(change.Value).Outcome);
        team.Follow(before);

        AssertOnShare(team.Files, Part.Levels, 3);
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

    /// <summary>
    /// A data folder whose <c>levels.json</c>, <c>settings.json</c> and template <c>db</c> an admin changed twice, each version
    /// sealed (marks "11", "12" and "13"), with the admin's user file, and a team over a copy that has seen version 3.
    /// </summary>
    private Team SealedTeam()
    {
        Assert.Equal(WriteOutcome.Written, _data.Copy.Create(LevelsFile.Key, _kiler.Levels.ToContent()).Outcome);
        foreach (var part in (Part[])[Part.Settings, Part.Template])
        {
            Assert.Equal(WriteOutcome.Written, _data.Copy.Create(KeyOf(part), Content(part, "11", sealedFor: 1)).Outcome);
        }

        foreach (var part in Enum.GetValues<Part>())
        {
            Assert.Equal(WriteOutcome.Written, _data.Copy.Replace(KeyOf(part), 1, Content(part, "12", sealedFor: 2)).Outcome);
            Assert.Equal(WriteOutcome.Written, _data.Copy.Replace(KeyOf(part), 2, Content(part, Sealed, sealedFor: 3)).Outcome);
        }

        var user = _kiler.User(Admin, level: 3, canEdit: true, isAdmin: true, adminKey: AdminKeyLock.PublicAndPrivateKey, seal: true);
        Assert.Equal(WriteOutcome.Written, _data.Copy.Create(UserFile.KeyOf(Admin), user.ToContent()).Outcome);
        _copy = _data.OpenCopy(_time);
        _copy.Load();
        var team = new Team(_copy);
        foreach (var part in Enum.GetValues<Part>())
        {
            AssertOnShare(team.Files, part, 3);
        }

        return team;
    }

    /// <summary>The team follows a load, and another 31 s later, so the copy has reported a change outside Kiler that waits to settle.</summary>
    private void Report(Team team)
    {
        team.Follow(Copy.Load());
        _time.Advance(TimeSpan.FromSeconds(31));
        team.Follow(Copy.Load());
    }

    /// <summary>Changes the file of <paramref name="part"/> on the share, at its current version, outside the copy of the team.</summary>
    private void Make(Part part, Change change)
    {
        var path = PathOf(part);
        switch (change)
        {
            case Change.EditedInPlace:
                EditInPlace(part, "98", TimeSpan.FromMinutes(1));
                break;
            case Change.OlderSealedVersion:
                var older = File.ReadAllBytes(Path.Combine([_data.Folder, "history", .. FolderOf(part), "v2.json"]));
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

    /// <summary>Writes <paramref name="mark"/> into the file of <paramref name="part"/> in place, at its version, its write time <paramref name="after"/> its creation.</summary>
    private void EditInPlace(Part part, string mark, TimeSpan after)
    {
        var path = PathOf(part);
        var content = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)));
        Mark(part, content, mark);
        File.WriteAllText(path, content.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, File.GetCreationTimeUtc(path).Add(after));
    }

    /// <summary>Puts a file of <paramref name="part"/> with <paramref name="content"/> on the share at <paramref name="version"/>, as Kiler leaves a file, not edited in place.</summary>
    private void WriteAt(Part part, int version, JsonObject content)
    {
        var path = PathOf(part);
        var document = new JsonObject { ["id"] = KeyOf(part).Id, ["version"] = version };
        foreach (var (name, value) in content)
        {
            document[name] = value?.DeepClone();
        }

        File.Delete(path);
        File.WriteAllText(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
        File.SetCreationTimeUtc(path, File.GetLastWriteTimeUtc(path));
    }

    private static AdminResult PutBack(Session admin, Team team, Part part) => part switch
    {
        Part.Levels => AdminActions.PutBackLevels(admin, team),
        Part.Settings => AdminActions.PutBackSettings(admin, team),
        _ => AdminActions.PutBackTemplate(admin, team, "db"),
    };

    /// <summary>The newest version of <paramref name="part"/> that the admin key sealed, with its mark.</summary>
    private (int Version, bool OnShare, string Mark)? Newest(TeamFiles files, Part part) => part switch
    {
        Part.Levels => files.SealedLevels(PublicKey) is { } levels ? (levels.Version, levels.OnShare, levels.Model.Levels[3].Name) : null,
        Part.Settings => files.SealedSettings(PublicKey) is { } settings ? (settings.Version, settings.OnShare, settings.Model.AutoLockMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
        _ => files.SealedTemplate(PublicKey, "db") is { } template ? (template.Version, template.OnShare, template.Model.Name) : null,
    };

    /// <summary>The sealed version 3, as its mark says, is the file on the share at <paramref name="version"/>.</summary>
    private void AssertOnShare(TeamFiles files, Part part, int version) =>
        Assert.Equal((version, true, Sealed), Newest(files, part));

    /// <summary>What a session takes is the sealed file on the share.</summary>
    private static void AssertTaken(TeamFiles files, Part part, Session session)
    {
        switch (part)
        {
            case Part.Levels:
                Assert.Equal(Sealed, files.LevelsFor(session)!.Levels[3].Name);
                break;
            case Part.Settings:
                Assert.Equal(13, AutoLock.MinutesOf(files, session.AdminPublicKey));
                break;
            default:
                Assert.Same(files.Templates["db"], files.TemplatesFor(session)["db"]);
                Assert.True(files.Templates["db"].Model!.IsSealedFor(session), "The template on the share is not sealed for the session.");
                break;
        }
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
                var template = Template("db", mark);
                return (sealedFor is { } templateVersion ? template.Sealed(key, templateVersion) : template).ToContent();
        }
    }

    /// <summary>A template of <paramref name="id"/> with the fields of the database of a Kiler of three levels, named <paramref name="name"/>, not sealed.</summary>
    private static TemplateFile Template(string id, string name)
    {
        var db = InitialTemplates.For(3)[0];
        return new TemplateFile(id, name, db.Icon, db.Fields);
    }

    /// <summary>Puts <paramref name="mark"/> into the content of a file of <paramref name="part"/>, as a hand edit.</summary>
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

    private static DocumentKey KeyOf(Part part) => part switch
    {
        Part.Levels => LevelsFile.Key,
        Part.Settings => SettingsFile.Key,
        _ => TemplateFile.KeyOf("db"),
    };

    /// <summary>The folders of the history of <paramref name="part"/> under <c>history\</c>.</summary>
    private static string[] FolderOf(Part part) => part switch
    {
        Part.Levels => ["levels"],
        Part.Settings => ["settings"],
        _ => ["templates", "db"],
    };

    private string PathOf(Part part) => part switch
    {
        Part.Levels => Path.Combine(_data.Folder, "levels.json"),
        Part.Settings => Path.Combine(_data.Folder, "settings.json"),
        _ => Path.Combine(_data.Folder, "templates", "db.json"),
    };

    /// <summary>The version of the file of <paramref name="part"/> on the share, read from its file.</summary>
    private int VersionOnShare(Part part) =>
        (int)Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(PathOf(part), Encoding.UTF8)))["version"]!;

    private static Session SignInAs(TeamFiles files, string account)
    {
        Assert.True(SignIn.TryStart(files, account, TestKiler.Password, out var session, out var refusal), $"The sign-in was refused: {refusal}.");
        return session;
    }
}
