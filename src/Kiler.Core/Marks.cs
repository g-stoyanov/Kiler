using System.Collections.Immutable;
using Kiler.Storage;

namespace Kiler.Core;

/// <summary>Why an admin should look at a file (M4.18a and M4.18b, the decision "The marks" in <c>docs/tasks/M4.md</c>; docs/api.md, "Mark").</summary>
public enum MarkReason
{
    /// <summary>
    /// The file on the share is damaged or does not fit its model (<see cref="Mark.Invalid"/>), so its seal cannot be checked;
    /// a record or a stash so is left out of every list but the alerts.
    /// </summary>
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
    /// <c>isAdmin</c>, and, for a user file, not its user either; for a record or a stash that fits, not its <c>updatedBy</c>
    /// either. For an entry of the audit, the owner of its file is not its account, an admin too: whoever made the file
    /// (<see cref="Marks.OfAudit"/>).
    /// </summary>
    OwnerNotAllowed,

    /// <summary>
    /// The owner of a record or a stash (<see cref="Mark.Owner"/>) is not an admin now and has no <c>canEdit</c> that the admin
    /// key sealed: a reader wrote it, or the right was taken after the write, which Kiler cannot tell apart (M4.18b).
    /// </summary>
    OwnerNotEditor,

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
/// <param name="Owner">The account of the owner, for <see cref="MarkReason.OwnerNotAllowed"/> and <see cref="MarkReason.OwnerNotEditor"/>.</param>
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
/// <param name="Marks">
/// The marks: by the seal (for a record or a stash, which has none, only <see cref="MarkReason.Invalid"/>), then by the owner,
/// then the change outside Kiler.
/// </param>
public sealed record Alert(MarkedFile File, string? Id, bool InTrash, string? Name, SealedVersion? Sealed, ImmutableArray<Mark> Marks);

/// <summary>
/// The marks of an admin (M4.18a and M4.18b, the decision "The marks" in <c>docs/tasks/M4.md</c>) over the files of one request:
/// a user file not sealed by the admin key of the session, or whose owner is neither its user nor an admin now; a
/// <c>levels.json</c>, <c>settings.json</c> or template not sealed, or below the newest sealed version that the copy keeps, or
/// whose owner is not an admin now; a record or a stash whose owner is not an admin now and is not its <c>updatedBy</c>, or has
/// no sealed <c>canEdit</c>; a file damaged or that does not fit; an owner that is not a user's account; each document of the
/// data folder that the copy reports changed outside Kiler; and an entry of the audit whose file's owner is not its account.
/// An admin now is a user file whose <c>isAdmin</c> the admin key sealed, an editor now one whose <c>canEdit</c> it sealed. The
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
    private readonly ImmutableHashSet<string> _editors;
    private readonly ILookup<(MarkedFile File, string? Id, bool InTrash), OutsideChange> _outside;
    private readonly Dictionary<string, string?> _accounts = new(StringComparer.Ordinal);

    private Marks(string publicKey, TeamFiles files, IReadOnlyList<OutsideChange> outside, IOwnerAccounts owners)
    {
        _publicKey = publicKey;
        _files = files;
        _owners = owners;
        var sealedUsers = files.Users
            .Where(pair => pair.Value is { IsValid: true } user && user.Model.IsSealedBy(publicKey))
            .Select(pair => pair.Value.Model!)
            .ToList();
        _admins = [.. sealedUsers.Where(user => user.IsAdmin).Select(user => user.Account)];
        _editors = [.. sealedUsers.Where(user => user.CanEdit).Select(user => user.Account)];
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
    /// The marks of the record <paramref name="id"/> of the data folder, as <paramref name="view"/> reads it, for the record page
    /// (docs/api.md, "Record"): by its owner, and its change outside Kiler when <see cref="For"/> was given the changes, which
    /// the page is not (the M4.18b security review); empty without any.
    /// </summary>
    public ImmutableArray<Mark> OfRecord(string id, RecordView view)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(view);
        return OfItem(MarkedFile.Record, id, view.File, view.File.Model?.Authorship, inTrash: false);
    }

    /// <summary>
    /// The marks of an entry of the audit that <see cref="Audit.Read"/> gave (M4.18b, the decision "The Alerts screen"): an owner
    /// of its file that is not its account, an admin too, as only the Kiler of that account appends to it, or that gives no
    /// account. The owner is whoever made the file, as the appends keep it, so the mark names who made it. None while the
    /// owners are not known.
    /// </summary>
    public ImmutableArray<Mark> OfAudit(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!_owners.Known)
        {
            return [];
        }

        return AccountOf(entry.Owner) switch
        {
            null => [new Mark(MarkReason.OwnerUnknown)],
            var account when string.Equals(account, entry.Account, StringComparison.Ordinal) => [],
            var account => [new Mark(MarkReason.OwnerNotAllowed, Owner: account)],
        };
    }

    /// <summary>
    /// The files with marks, and those whose newest sealed version is not the file on the share, which Kiler takes from the
    /// copy: in the order of <see cref="MarkedFile"/>, each kind by id, a file before its copy in the trash. The stashes and the
    /// records, those of the trash too, and their names, come from <paramref name="records"/>, the set of the request.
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

        foreach (var id in records.Stashes.Keys.Union(OutsideIds(MarkedFile.Stash), StringComparer.Ordinal))
        {
            var stash = records.Stashes.GetValueOrDefault(id);
            Add(MarkedFile.Stash, id, inTrash: false, stash?.Model?.Name, null, OfItem(MarkedFile.Stash, id, stash, stash?.Model?.Authorship, inTrash: false));
        }

        // The records of the trash too, as a restore makes them live again with the same owner (a move, M2.5).
        (ImmutableSortedDictionary<string, RecordView> Folder, bool InTrash)[] folders = [(records.Records, false), (records.Trash, true)];
        foreach (var (folder, inTrash) in folders)
        {
            foreach (var id in folder.Keys.Union(OutsideIds(MarkedFile.Record, inTrash), StringComparer.Ordinal))
            {
                var file = folder.GetValueOrDefault(id)?.File;
                Add(MarkedFile.Record, id, inTrash, file?.Model?.Name, null, OfItem(MarkedFile.Record, id, file, file?.Model?.Authorship, inTrash));
            }
        }

        // A file of another kind in the trash has only its change outside Kiler.
        foreach (var group in _outside.Where(group => group.Key.InTrash && group.Key.File != MarkedFile.Record))
        {
            var (file, id, inTrash) = group.Key;
            var marks = ImmutableArray.CreateBuilder<Mark>();
            AddOutside(file, id, inTrash, marks);
            Add(file, id, inTrash, null, null, marks.ToImmutable());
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
    /// The mark by the owner of <paramref name="file"/>, a user file or a whole file: as <see cref="OwnerOf"/>; then an owner
    /// that is not <paramref name="itsUser"/> and not an admin now.
    /// </summary>
    private void ByOwner<T>(TeamFile<T> file, string? itsUser, ImmutableArray<Mark>.Builder marks)
        where T : class
    {
        if (OwnerOf(file, marks) is { } account && !string.Equals(account, itsUser, StringComparison.Ordinal) && !_admins.Contains(account))
        {
            marks.Add(new Mark(MarkReason.OwnerNotAllowed, Owner: account));
        }
    }

    /// <summary>
    /// The marks of a record or a stash (M4.18b): <see cref="MarkReason.Invalid"/> for a file that does not fit, as no list but
    /// the alerts shows it; by its owner (<see cref="ByAuthor"/>); and its change outside Kiler. A file gone has only the last.
    /// </summary>
    private ImmutableArray<Mark> OfItem<T>(MarkedFile kind, string id, TeamFile<T>? file, Authorship? authorship, bool inTrash)
        where T : class
    {
        var marks = ImmutableArray.CreateBuilder<Mark>();
        if (file is not null)
        {
            if (!file.IsValid)
            {
                marks.Add(new Mark(MarkReason.Invalid, Invalid: file.Invalid));
            }

            ByAuthor(file, authorship?.UpdatedBy, marks);
        }

        AddOutside(kind, id, inTrash, marks);
        return marks.ToImmutable();
    }

    /// <summary>
    /// The marks by the owner of a record or a stash, as <see cref="OwnerOf"/>; none for an admin now, as a write back of an
    /// admin has the admin as its owner and the author in <c>updatedBy</c>, and an admin without <c>canEdit</c> still writes the
    /// stashes (M6.22). Else an owner that is not <paramref name="author"/>, the <c>updatedBy</c> of a file that fits, and an
    /// owner who is not an editor now, each a mark of its own, as each says another thing (decided by the user in M4.18b).
    /// </summary>
    private void ByAuthor<T>(TeamFile<T> file, string? author, ImmutableArray<Mark>.Builder marks)
        where T : class
    {
        if (OwnerOf(file, marks) is not { } account || _admins.Contains(account))
        {
            return;
        }

        if (author is not null && !string.Equals(account, author, StringComparison.Ordinal))
        {
            marks.Add(new Mark(MarkReason.OwnerNotAllowed, Owner: account));
        }

        if (!_editors.Contains(account))
        {
            marks.Add(new Mark(MarkReason.OwnerNotEditor, Owner: account));
        }
    }

    /// <summary>
    /// The account of the owner of <paramref name="file"/> for its marks by the owner: <c>null</c> while the owners are not known
    /// or the layer did not read it with the file; and <c>null</c> with the mark <see cref="MarkReason.OwnerUnknown"/> for an
    /// owner that is not an account.
    /// </summary>
    private string? OwnerOf<T>(TeamFile<T> file, ImmutableArray<Mark>.Builder marks)
        where T : class
    {
        if (!_owners.Known || !file.OwnerRead)
        {
            return null;
        }

        var account = AccountOf(file.Owner);
        if (account is null)
        {
            marks.Add(new Mark(MarkReason.OwnerUnknown));
        }

        return account;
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

    /// <summary>
    /// The ids of the files of <paramref name="file"/> in their folder, or in the trash, that the copy reports changed outside
    /// Kiler, such as a user file gone.
    /// </summary>
    private IEnumerable<string> OutsideIds(MarkedFile file, bool inTrash = false) =>
        _outside.Where(group => group.Key.File == file && group.Key.InTrash == inTrash && group.Key.Id is not null).Select(group => group.Key.Id!);
}
