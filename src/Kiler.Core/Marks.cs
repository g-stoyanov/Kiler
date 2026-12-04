using System.Collections.Immutable;
using Kiler.Storage;

namespace Kiler.Core;

/// <summary>Why an admin should look at a file (M4.18a, the decision "The marks" in <c>docs/tasks/M4.md</c>; docs/api.md, "Mark").</summary>
public enum MarkReason
{
    /// <summary>The file on the share is damaged or does not fit its model (<see cref="Mark.Invalid"/>), so its seal cannot be checked.</summary>
    Invalid,

    /// <summary>The file fits, but the admin key did not seal it.</summary>
    NotSealed,

    /// <summary>
    /// A <c>levels.json</c>, <c>settings.json</c> or template whose seal verifies, while the copy keeps a newer sealed version,
    /// which Kiler takes: an older sealed version copied back from <c>history\</c> (M4.16).
    /// </summary>
    OlderSealed,

    /// <summary>
    /// The owner of the file (<see cref="Mark.Owner"/>) is not an admin now, one whose user file the admin key sealed with
    /// <c>isAdmin</c>, and, for a user file, not its user either.
    /// </summary>
    OwnerNotAllowed,

    /// <summary>The owner of the file cannot be read, or is not a user's account (<see cref="IOwnerAccounts.AccountOf"/>).</summary>
    OwnerUnknown,

    /// <summary>The local copy reports the file changed outside Kiler (<see cref="DataCopy.ToRestore"/>): <see cref="Mark.Outside"/> and <see cref="Mark.LastGood"/>.</summary>
    ChangedOutside,
}

/// <summary>A kind of file that the alerts name (M4.18a), in the order of the alerts.</summary>
public enum MarkedFile
{
    Levels,
    Settings,
    User,
    Template,
    Stash,
    Record,
}

/// <summary>One reason why an admin should look at a file, with what it names (docs/api.md, "Mark").</summary>
/// <param name="Reason">The reason.</param>
/// <param name="Owner">The account of the owner, for <see cref="MarkReason.OwnerNotAllowed"/>.</param>
/// <param name="Outside">How the file was changed, for <see cref="MarkReason.ChangedOutside"/>.</param>
/// <param name="LastGood">The version of the last good bytes that the copy keeps, for <see cref="MarkReason.ChangedOutside"/>.</param>
/// <param name="Invalid">
/// Why the file does not fit, for <see cref="MarkReason.Invalid"/>: a JSON field or the damage, never a value of the file
/// (<see cref="TeamFile{T}.Invalid"/>).
/// </param>
public sealed record Mark(MarkReason Reason, string? Owner = null, OutsideReason? Outside = null, int? LastGood = null, string? Invalid = null);

/// <summary>The newest version of a whole file that the admin key sealed, which Kiler takes, and whether it is the file on the share (<see cref="SealedFile{T}"/>).</summary>
public sealed record SealedVersion(int Version, bool OnShare);

/// <summary>A file that an admin should look at, with its marks (docs/api.md, <c>GET /api/admin/alerts</c>).</summary>
/// <param name="File">The kind of file.</param>
/// <param name="Id">The account, or the id of the template, stash or record; <c>null</c> for <c>levels.json</c> and <c>settings.json</c>.</param>
/// <param name="InTrash">Whether it is the file in the trash.</param>
/// <param name="Name">The display name of a user, the name of a template, stash or record; <c>null</c> for one that does not fit or is gone.</param>
/// <param name="Sealed">
/// For <c>levels.json</c>, <c>settings.json</c> and a template, the newest version that the admin key sealed, which Kiler takes;
/// <c>null</c> without one, and for the other files.
/// </param>
/// <param name="Marks">The marks: by the seal, then by the owner, then the change outside Kiler.</param>
public sealed record Alert(MarkedFile File, string? Id, bool InTrash, string? Name, SealedVersion? Sealed, ImmutableArray<Mark> Marks);

/// <summary>
/// The marks of an admin (M4.18a, the decision "The marks" in <c>docs/tasks/M4.md</c>) over the files of one request: a user
/// file not sealed by the admin key of the session, or whose owner is neither its user nor an admin now; a <c>levels.json</c>,
/// <c>settings.json</c> or template not sealed, or below the newest sealed version that the copy keeps, or whose owner is not an
/// admin now; a file damaged or that does not fit; an owner that is not a user's account; and each document of the data folder
/// that the copy reports changed outside Kiler. An admin now is a user file whose <c>isAdmin</c> the admin key sealed. The
/// marks by the owner come only while <see cref="IOwnerAccounts.Known"/>, and only for a file whose owner the layer read with
/// it (<see cref="TeamFile{T}.OwnerRead"/>), so a file that this Kiler wrote has none until the next load. Made for one request,
/// as it keeps the accounts of the owners that it looked up; not safe across threads.
/// </summary>
public sealed class Marks
{
    private readonly string _publicKey;
    private readonly TeamFiles _files;
    private readonly IOwnerAccounts _owners;
    private readonly ImmutableHashSet<string> _admins;
    private readonly ILookup<(MarkedFile File, string? Id, bool InTrash), OutsideChange> _outside;
    private readonly Dictionary<string, string?> _accounts = new(StringComparer.Ordinal);

    private Marks(string publicKey, TeamFiles files, IReadOnlyList<OutsideChange> outside, IOwnerAccounts owners)
    {
        _publicKey = publicKey;
        _files = files;
        _owners = owners;
        _admins = [.. files.Users
            .Where(pair => pair.Value is { IsValid: true } user && user.Model.IsAdmin && user.Model.IsSealedBy(publicKey))
            .Select(pair => pair.Key)];
        _outside = outside
            .Select(change => (Change: change, File: FileOf(change.Key)))
            .Where(pair => pair.File is not null)
            .ToLookup(pair => (File: pair.File!.Value, Id: IdOf(pair.Change.Key), pair.Change.InTrash), pair => pair.Change);
    }

    /// <summary>
    /// The marks for <paramref name="session"/> over <paramref name="files"/> and the changes outside Kiler that the copy lists
    /// (<see cref="DataCopy.ToRestore"/>); <c>null</c> for a session that is not an admin's, which gets no marks.
    /// </summary>
    public static Marks? For(Session? session, TeamFiles files, IReadOnlyList<OutsideChange> outside, IOwnerAccounts owners)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(outside);
        ArgumentNullException.ThrowIfNull(owners);
        return session is { IsAdmin: true, AdminPublicKey: { } publicKey } ? new Marks(publicKey, files, outside, owners) : null;
    }

    /// <summary>The marks of the user file of <paramref name="account"/>, for the users list; empty without any.</summary>
    public ImmutableArray<Mark> OfUser(string account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var marks = ImmutableArray.CreateBuilder<Mark>();
        if (_files.Users.TryGetValue(account, out var user))
        {
            if (!user.IsValid)
            {
                marks.Add(new Mark(MarkReason.Invalid, Invalid: user.Invalid));
            }
            else if (!user.Model.IsSealedBy(_publicKey))
            {
                marks.Add(new Mark(MarkReason.NotSealed));
            }

            ByOwner(user, account, marks);
        }

        AddOutside(MarkedFile.User, account, inTrash: false, marks);
        return marks.ToImmutable();
    }

    /// <summary>
    /// The files with marks, and those whose newest sealed version is not the file on the share, which Kiler takes from the
    /// copy: in the order of <see cref="MarkedFile"/>, each kind by id, a file before its copy in the trash. The names of the
    /// stashes and the records come from <paramref name="records"/>, the set of the request.
    /// </summary>
    public ImmutableArray<Alert> Alerts(RecordSet records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var alerts = new List<Alert>();
        void Add(MarkedFile file, string? id, bool inTrash, string? name, SealedVersion? newest, ImmutableArray<Mark> marks)
        {
            if (!marks.IsEmpty || newest is { OnShare: false })
            {
                alerts.Add(new Alert(file, id, inTrash, name, newest, marks));
            }
        }

        var levels = _files.SealedLevels(_publicKey);
        Add(MarkedFile.Levels, null, inTrash: false, null, Sealed(levels), OfWhole(MarkedFile.Levels, null, _files.Levels, levels));
        var settings = _files.SealedSettings(_publicKey);
        Add(MarkedFile.Settings, null, inTrash: false, null, Sealed(settings), OfWhole(MarkedFile.Settings, null, _files.Settings, settings));
        foreach (var account in _files.Users.Keys.Union(OutsideIds(MarkedFile.User), StringComparer.Ordinal))
        {
            Add(MarkedFile.User, account, inTrash: false, _files.Users.GetValueOrDefault(account)?.Model?.DisplayName, null, OfUser(account));
        }

        foreach (var id in _files.Templates.Keys.Union(_files.KeptTemplates.Keys, StringComparer.Ordinal).Union(OutsideIds(MarkedFile.Template), StringComparer.Ordinal))
        {
            // The name of the template that Kiler takes, as TemplatesFor gives it to the admin.
            var newest = _files.SealedTemplate(_publicKey, id);
            var onShare = _files.Templates.GetValueOrDefault(id);
            Add(MarkedFile.Template, id, inTrash: false, (newest?.Model ?? onShare?.Model)?.Name, Sealed(newest), OfWhole(MarkedFile.Template, id, onShare, newest));
        }

        // The stashes and the records have only their changes outside Kiler here (M4.18b adds their marks by the owner), and so
        // has a file of any kind in the trash.
        foreach (var group in _outside.Where(group => group.Key.InTrash || group.Key.File is MarkedFile.Stash or MarkedFile.Record))
        {
            var (file, id, inTrash) = group.Key;
            var marks = ImmutableArray.CreateBuilder<Mark>();
            AddOutside(file, id, inTrash, marks);
            Add(file, id, inTrash, NameOf(file, id, inTrash, records), null, marks.ToImmutable());
        }

        return [.. alerts
            .OrderBy(alert => alert.File)
            .ThenBy(alert => alert.Id, StringComparer.Ordinal)
            .ThenBy(alert => alert.InTrash)];
    }

    /// <summary>The kind of file of a document of the data folder; <c>null</c> for a private folder and a document of no kind that the alerts name.</summary>
    private static MarkedFile? FileOf(DocumentKey key) => key switch
    {
        { Account: not null } => null,
        { Folder: null, Id: DataFolder.Levels } => MarkedFile.Levels,
        { Folder: null, Id: DataFolder.Settings } => MarkedFile.Settings,
        { Folder: DataFolder.Users } => MarkedFile.User,
        { Folder: DataFolder.Templates } => MarkedFile.Template,
        { Folder: DataFolder.Stashes } => MarkedFile.Stash,
        { Folder: DataFolder.Records } => MarkedFile.Record,
        _ => null,
    };

    /// <summary>The id of a document as an alert names it: <c>null</c> for those at the root, <c>levels.json</c> and <c>settings.json</c>.</summary>
    private static string? IdOf(DocumentKey key) => key.Folder is null ? null : key.Id;

    private static SealedVersion? Sealed<T>(SealedFile<T>? newest)
        where T : class =>
        newest is null ? null : new SealedVersion(newest.Version, newest.OnShare);

    /// <summary>
    /// The marks of a whole file that the seal covers with its version, <c>levels.json</c>, <c>settings.json</c> or a template:
    /// of the file on the share, when there is one, and its change outside Kiler.
    /// </summary>
    private ImmutableArray<Mark> OfWhole<T>(MarkedFile file, string? id, TeamFile<T>? onShare, SealedFile<T>? newest)
        where T : class, ISealedFile
    {
        var marks = ImmutableArray.CreateBuilder<Mark>();
        if (onShare is not null)
        {
            if (!onShare.IsValid)
            {
                marks.Add(new Mark(MarkReason.Invalid, Invalid: onShare.Invalid));
            }
            else if (!onShare.Model.IsSealedBy(_publicKey))
            {
                marks.Add(new Mark(MarkReason.NotSealed));
            }
            else if (newest is { OnShare: false })
            {
                marks.Add(new Mark(MarkReason.OlderSealed));
            }

            ByOwner(onShare, null, marks);
        }

        AddOutside(file, id, inTrash: false, marks);
        return marks.ToImmutable();
    }

    /// <summary>
    /// The mark by the owner of <paramref name="file"/>: none while the owners are not known or the layer did not read it with
    /// the file; an owner that is not an account; an owner that is not <paramref name="itsUser"/> and not an admin now.
    /// </summary>
    private void ByOwner<T>(TeamFile<T> file, string? itsUser, ImmutableArray<Mark>.Builder marks)
        where T : class
    {
        if (!_owners.Known || !file.OwnerRead)
        {
            return;
        }

        var account = AccountOf(file.Owner);
        if (account is null)
        {
            marks.Add(new Mark(MarkReason.OwnerUnknown));
        }
        else if (!string.Equals(account, itsUser, StringComparison.Ordinal) && !_admins.Contains(account))
        {
            marks.Add(new Mark(MarkReason.OwnerNotAllowed, Owner: account));
        }
    }

    /// <summary>The account of an owner, looked up once per request, as a team has few owners.</summary>
    private string? AccountOf(string? owner)
    {
        if (owner is null)
        {
            return null;
        }

        if (!_accounts.TryGetValue(owner, out var account))
        {
            account = _owners.AccountOf(owner);
            _accounts[owner] = account;
        }

        return account;
    }

    private void AddOutside(MarkedFile file, string? id, bool inTrash, ImmutableArray<Mark>.Builder marks)
    {
        foreach (var change in _outside[(file, id, inTrash)])
        {
            marks.Add(new Mark(MarkReason.ChangedOutside, Outside: change.Reason, LastGood: change.LastGood));
        }
    }

    /// <summary>The ids of the files of <paramref name="file"/> in their folder that the copy reports changed outside Kiler, such as a user file gone.</summary>
    private IEnumerable<string> OutsideIds(MarkedFile file) =>
        _outside.Where(group => group.Key.File == file && !group.Key.InTrash && group.Key.Id is not null).Select(group => group.Key.Id!);

    /// <summary>The name of a stash or a record as the set of the request reads it; <c>null</c> for one that does not fit or is gone, and for a file of another kind in the trash.</summary>
    private static string? NameOf(MarkedFile file, string? id, bool inTrash, RecordSet records) => (file, id, inTrash) switch
    {
        (MarkedFile.Stash, { } stash, false) => records.Stashes.GetValueOrDefault(stash)?.Model?.Name,
        (MarkedFile.Record, { } record, _) => (inTrash ? records.Trash : records.Records).GetValueOrDefault(record)?.File.Model?.Name,
        _ => null,
    };
}
