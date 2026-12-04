using System.Diagnostics.CodeAnalysis;
using Kiler.Crypto;
using Kiler.Storage;

namespace Kiler.Core;

/// <summary>
/// The admin actions (M4.6, design 7.6, step 7 of M4): a new user, a new temporary password with a level (a change of level,
/// or a forgotten password), the editor and admin rights, and the rename of a level. An action that gives keys gives those of
/// a level that the admin chose, never of the level of a user file, and locks the admin's keys of the levels 1 to the user's
/// level with a temporary password that Kiler makes (<see cref="Password.NewTemporary"/>), sets <c>mustChangePassword</c>,
/// and gives the password once, in its result. Each writes through the team, over the version that the team has
/// (<see cref="Team.Create"/>, <see cref="Team.Replace(UserFile, int)"/>, <see cref="Team.Replace(LevelsFile, int)"/>).
/// The caller has checked <see cref="Need.Admin"/>; an action checks again that the admin holds every level of
/// <c>levels.json</c> as the team has it now (<see cref="Session.HoldsEvery"/>), as it may have changed since. Decided by the
/// user in M4.6: no action changes the admin's own user file, an admin's level is not lowered below the top level, and a user
/// has a level from 1, as a file without keys cannot sign in (M4.4). A change that the admin makes reaches a signed-in user at
/// their next sign-in, and makes their change of password ask for one (M4.5a).
/// <para>
/// The seal (M4.14, docs/tasks/M3.md, "What the seal covers"): each action seals what it writes with the admin key of the
/// session, so it refuses a session without one (<see cref="AdminOutcome.NoAdminKey"/>). A temporary password locks the
/// public key of the admin key, which every user gets, and its private key for an admin; taking the admin right away drops
/// the private key from the file. An action keeps a right or a level of a user file only from a file that the admin key
/// sealed, so it never seals what someone wrote into a file (decided by the user in M4.14): from a file whose seal fails it
/// keeps only the display name, a new temporary password makes the user a reader without the admin right, and a change of
/// the rights that keeps the level and the keys is <see cref="AdminOutcome.UserNotSealed"/>, as is making an admin of a
/// file that says <c>isAdmin</c> itself (M4.14 security review). A rename seals only a
/// <c>levels.json</c> that the admin key sealed (<see cref="AdminOutcome.LevelsNotSealed"/>, decided by the user in M4.14).
/// The put back (M4.16c, <see cref="PutBackLevels"/>, <see cref="PutBackSettings"/>, <see cref="PutBackTemplate"/>) writes
/// the newest version of a whole file that the admin key sealed back on the share.
/// </para>
/// </summary>
public static class AdminActions
{
    public const string AccountInvalid =
        "account is not a name of 1 to 64 letters a to z, digits, '.', '-' and '_', with no '.' at its start or end, nor a name of a device.";

    /// <summary>
    /// The highest version that a put back seals (decided by the user in M4.16c, after its security review): anyone who can
    /// write the share can set the version of a file up to <see cref="int.MaxValue"/>, and a sealed version at the end of the
    /// range would be the newest in every copy for good, as no version can follow it. No file of a team comes near it.
    /// </summary>
    public const int MaxPutBackVersion = 1_000_000_000;

    /// <summary>
    /// Whether the keys of <paramref name="user"/> are those of the levels 1 to its level, no more and no fewer: the list of
    /// users marks a file with a level without its key, or a key above it (M4.6). It sees the names of the keys only: whether a
    /// key is the key of its level, only the user's password can tell.
    /// </summary>
    public static bool KeysMatchLevel(UserFile user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Keys.Keys.Keys.Order().SequenceEqual(Enumerable.Range(1, user.Level));
    }

    /// <summary>
    /// Whether the team has fewer than two admins, user files with <c>isAdmin</c> sealed by the admin key of
    /// <paramref name="adminPublicKey"/>, the public key of the admin's session: the list warns then (design 7.7). A forged
    /// <c>isAdmin</c> does not count (M4.14), nor does any file without a public key.
    /// </summary>
    public static bool FewAdmins(TeamFiles files, string? adminPublicKey)
    {
        ArgumentNullException.ThrowIfNull(files);
        return adminPublicKey is null || files.Users.Values.Count(file => file.IsValid && file.Model.IsAdmin && file.Model.IsSealedBy(adminPublicKey)) < 2;
    }

    /// <summary>
    /// A new user (design 7.6): the user file of <paramref name="account"/> with the admin's keys of the levels 1 to
    /// <paramref name="level"/> and the public key of the admin key, locked with a new temporary password, and sealed. The
    /// account is a Windows user name, made the account as a Kiler makes its own (<see cref="AccountName.From"/>). An account
    /// with a user file, or one that had one, is <see cref="AdminOutcome.Exists"/>. PBKDF2 runs once.
    /// </summary>
    /// <exception cref="SessionLockedException">The session was locked before or while its keys were locked.</exception>
    public static AdminResult NewUser(Session admin, Team team, string? account, string? displayName, int level, bool canEdit)
    {
        ArgumentNullException.ThrowIfNull(team);
        var files = team.Files;
        if (!TryLevels(admin, files, out var levels, out var refusal))
        {
            return new(refusal);
        }

        if (account is null || displayName is null)
        {
            return new(AdminOutcome.Invalid, account is null ? "account is missing." : "displayName is missing.");
        }

        if (AccountName.From(account) is not { } name)
        {
            return new(AdminOutcome.Invalid, AccountInvalid);
        }

        if ((LevelInvalid(level, levels.Model) ?? UserFile.Invalid(displayName, level)) is { } invalid)
        {
            return new(AdminOutcome.Invalid, invalid);
        }

        if (files.Users.ContainsKey(name))
        {
            return new(AdminOutcome.Exists);
        }

        var temporary = Password.NewTemporary();
        var user = Seal(admin, new UserFile(name, displayName, level, canEdit, isAdmin: false, mustChangePassword: true, admin.LockKeys(level, withAdminKey: false, temporary)));
        return Write(() => team.Create(user), null, new(AdminOutcome.Done, User: user, TemporaryPassword: temporary));
    }

    /// <summary>
    /// A new temporary password with the level that the admin gives (design 7.6), for a change of level and for a forgotten
    /// password alike: the admin's keys of the levels 1 to <paramref name="level"/> only, locked with it, with the public key
    /// of the admin key, and its private key for an admin. Never the level of the user file, which its user can write: a user
    /// who wrote a higher level into their own file would get its keys from the admin (security review, decided by the user in
    /// M4.6). An admin's level is not lowered below the top level (<see cref="AdminOutcome.AdminLevel"/>). The rights are kept
    /// only from a file that the admin key sealed; from any other the user becomes a reader without the admin right (M4.14).
    /// </summary>
    /// <exception cref="SessionLockedException">The session was locked before or while its keys were locked.</exception>
    public static AdminResult ChangeLevel(Session admin, Team team, string account, int level)
    {
        ArgumentNullException.ThrowIfNull(team);
        var files = team.Files;
        if (!TryLevels(admin, files, out var levels, out var refusal) || !TryUser(admin, files, account, out var user, out var version, out refusal))
        {
            return new(refusal);
        }

        if (LevelInvalid(level, levels.Model) is { } invalid)
        {
            return new(AdminOutcome.Invalid, invalid);
        }

        // A forged canEdit or isAdmin is not sealed again under the admin key, nor does it get the private key.
        var sealedByAdmin = IsSealed(admin, user);
        var isAdmin = sealedByAdmin && user.IsAdmin;
        if (isAdmin && level < levels.Model.Top)
        {
            return new(AdminOutcome.AdminLevel);
        }

        var temporary = Password.NewTemporary();
        var keys = admin.LockKeys(level, withAdminKey: isAdmin, temporary);
        var changed = Seal(admin, new UserFile(user.Account, user.DisplayName, level, sealedByAdmin && user.CanEdit, isAdmin, mustChangePassword: true, keys));
        return Write(() => team.Replace(changed, version), version, new(AdminOutcome.Done, User: changed, TemporaryPassword: temporary));
    }

    /// <summary>
    /// The editor and admin rights. Making someone an admin gives them the top level, with the admin's keys of every level and
    /// the admin key locked with a new temporary password, as an admin holds them all (decided at the start of M4); the other
    /// changes keep the keys, the level and the password, and taking the admin right away drops the private key of the admin
    /// key from the file (M4.14: the user knew it, and an untrusted one is item 5 of PLAN section 10). Those keep what only
    /// a file that the admin key sealed may give, so they refuse any other (<see cref="AdminOutcome.UserNotSealed"/>), and a
    /// new temporary password seals it first. Only a file that does not say <c>isAdmin</c> itself is made an admin, sealed or
    /// not: on a file that says it without a seal, <c>isAdmin</c> in the request is what the list showed, not a choice of the
    /// admin, so it is <see cref="AdminOutcome.UserNotSealed"/> too (M4.14 security review, decided by the user). Rights that
    /// are as they are already write nothing.
    /// <para>
    /// <paramref name="shownCanEdit"/> and <paramref name="shownIsAdmin"/> are the rights as the admin's list showed them:
    /// when the file has others now, the change was chosen on a list that is behind, and it is
    /// <see cref="AdminOutcome.Changed"/>, so the page reads the list again. They are compared by value, not by the version,
    /// as a user can write their file back as it was. Otherwise a user who wrote <c>isAdmin</c>, waited for the list, and took
    /// it back would be made an admin by a change of the editor right, which sends <c>isAdmin</c> as the list showed it
    /// (M4.14 security review, pass 2, decided by the user); and another admin's change would be undone without a word.
    /// </para>
    /// </summary>
    /// <exception cref="SessionLockedException">The session was locked before or while its keys were locked.</exception>
    public static AdminResult SetRights(Session admin, Team team, string account, bool canEdit, bool isAdmin, bool shownCanEdit, bool shownIsAdmin)
    {
        ArgumentNullException.ThrowIfNull(team);
        var files = team.Files;
        if (!TryLevels(admin, files, out var levels, out var refusal) || !TryUser(admin, files, account, out var user, out var version, out refusal))
        {
            return new(refusal);
        }

        if (user.CanEdit != shownCanEdit || user.IsAdmin != shownIsAdmin)
        {
            return new(AdminOutcome.Changed);
        }

        // Only a file that does not say isAdmin itself is made an admin: the page sends the rights whole, so isAdmin as the
        // list showed it is no request to make an admin (M4.14 security review).
        if (isAdmin && !user.IsAdmin)
        {
            var temporary = Password.NewTemporary();
            var keys = admin.LockKeys(levels.Model.Top, withAdminKey: true, temporary);
            var raised = Seal(admin, new UserFile(user.Account, user.DisplayName, levels.Model.Top, canEdit, isAdmin: true, mustChangePassword: true, keys));
            return Write(() => team.Replace(raised, version), version, new(AdminOutcome.Done, User: raised, TemporaryPassword: temporary));
        }

        if (!IsSealed(admin, user))
        {
            return new(AdminOutcome.UserNotSealed);
        }

        if (canEdit == user.CanEdit && isAdmin == user.IsAdmin)
        {
            return new(AdminOutcome.Done, User: user);
        }

        // Only an admin's file keeps the private key: the user's own password locks it, so it is dropped, not locked again.
        var kept = isAdmin ? user.Keys : new LockedKeys(user.Keys.Salt, user.Keys.Keys, user.Keys.AdminPublicKey);
        var changed = Seal(admin, new UserFile(user.Account, user.DisplayName, user.Level, canEdit, isAdmin, user.MustChangePassword, kept));
        return Write(() => team.Replace(changed, version), version, new(AdminOutcome.Done, User: changed));
    }

    /// <summary>
    /// Renames <paramref name="level"/> in <c>levels.json</c> (decided at the start of M4: the levels screen only renames), and
    /// seals it for its next version (M4.14). The checks and the recovery set stay as they are. A name as it is already writes
    /// nothing. Only a <c>levels.json</c> that the admin key sealed is renamed, so a rename never seals what someone changed
    /// in it, such as a level cut away or another recovery set (<see cref="AdminOutcome.LevelsNotSealed"/>). It is the newest
    /// sealed version (M4.16a), and only while that is the file on the share: a write through the copy makes only the version
    /// of the share plus one, which a Kiler that keeps a higher sealed version would not take, so the sealed version is put
    /// back first (decided by the user in M4.16).
    /// </summary>
    /// <exception cref="SessionLockedException">The session was locked before it.</exception>
    public static AdminResult RenameLevel(Session admin, Team team, int level, string? name)
    {
        ArgumentNullException.ThrowIfNull(team);
        if (!TryLevels(admin, team.Files, out var newest, out var refusal))
        {
            return new(refusal);
        }

        if (!newest.OnShare)
        {
            return new(AdminOutcome.LevelsNotSealed);
        }

        var levels = newest.Model;
        var version = newest.Version;

        if (level < 0 || level > levels.Top)
        {
            return new(AdminOutcome.Invalid, $"level is not from 0 to {levels.Top}.");
        }

        if (name is null)
        {
            return new(AdminOutcome.Invalid, "name is missing.");
        }

        var entries = levels.Levels.Select(entry => entry.Level == level ? entry with { Name = name } : entry).ToList();
        if (LevelsFile.Invalid(entries) is { } invalid)
        {
            return new(AdminOutcome.Invalid, invalid);
        }

        if (string.Equals(name, levels.Levels[level].Name, StringComparison.Ordinal))
        {
            return new(AdminOutcome.Done, Levels: levels);
        }

        // A version that has no next one (M4.16c security review): the seal of version + 1 would overflow.
        if (version == int.MaxValue)
        {
            return new(AdminOutcome.NotWritten);
        }

        var renamed = admin.UseAdminKey(adminKey => new LevelsFile(entries, levels.Recovery).Sealed(adminKey, version + 1));
        return Write(() => team.Replace(renamed, version), version, new(AdminOutcome.Done, Levels: renamed));
    }

    /// <summary>Puts back the newest <c>levels.json</c> that the admin key sealed (M4.16c), as <see cref="PutBack{T}"/> says.</summary>
    /// <exception cref="SessionLockedException">The session was locked before or while it sealed.</exception>
    public static AdminResult PutBackLevels(Session admin, Team team) =>
        PutBack(
            admin,
            team,
            LevelsFile.Key,
            (files, publicKey) => files.SealedLevels(publicKey),
            files => files.Levels,
            (levels, adminKey, version) => levels.Sealed(adminKey, version),
            (levels, version) => team.Replace(levels, version));

    /// <summary>Puts back the newest <c>settings.json</c> that the admin key sealed (M4.16c), as <see cref="PutBack{T}"/> says.</summary>
    /// <exception cref="SessionLockedException">The session was locked before or while it sealed.</exception>
    public static AdminResult PutBackSettings(Session admin, Team team) =>
        PutBack(
            admin,
            team,
            SettingsFile.Key,
            (files, publicKey) => files.SealedSettings(publicKey),
            files => files.Settings,
            (settings, adminKey, version) => settings.Sealed(adminKey, version),
            (settings, version) => team.Replace(settings, version));

    /// <summary>
    /// Puts back the newest version of the template <paramref name="id"/> that the admin key sealed (M4.16c), as
    /// <see cref="PutBack{T}"/> says. An id that cannot be one, or of a template that neither the share nor the copy has, has
    /// no sealed version.
    /// </summary>
    /// <exception cref="SessionLockedException">The session was locked before or while it sealed.</exception>
    public static AdminResult PutBackTemplate(Session admin, Team team, string? id)
    {
        if (!StorageName.IsValid(id))
        {
            // Checked as an admin first, as every action.
            ArgumentNullException.ThrowIfNull(team);
            return TryLevels(admin, team.Files, out _, out var refusal) ? new(AdminOutcome.NoSealedVersion) : new(refusal);
        }

        return PutBack(
            admin,
            team,
            TemplateFile.KeyOf(id),
            (files, publicKey) => files.SealedTemplate(publicKey, id),
            files => files.Templates.GetValueOrDefault(id),
            (template, adminKey, version) => template.Sealed(adminKey, version),
            (template, version) => team.Replace(template, version));
    }

    /// <summary>
    /// The newest <c>levels.json</c> of <paramref name="files"/> that the admin key sealed, on the share or in the copy
    /// (<see cref="TeamFiles.SealedLevels"/>, M4.16a), with its version, when the admin holds the admin key (M4.14) and every
    /// level of it, verified against its checks now; else <see cref="AdminOutcome.NoAdminKey"/>, or
    /// <see cref="AdminOutcome.LevelsChanged"/>, and the admin signs in again.
    /// </summary>
    /// <exception cref="SessionLockedException">The session is locked.</exception>
    private static bool TryLevels(Session admin, TeamFiles files, [NotNullWhen(true)] out SealedFile<LevelsFile>? levels, out AdminOutcome refusal)
    {
        ArgumentNullException.ThrowIfNull(admin);

        // An action that writes no key would not meet the lock otherwise.
        if (admin.IsLocked)
        {
            throw new SessionLockedException();
        }

        levels = null;
        if (!admin.HoldsAdminKey)
        {
            refusal = AdminOutcome.NoAdminKey;
            return false;
        }

        // HoldsAdminKey means a public key.
        levels = files.SealedLevels(admin.AdminPublicKey!);
        if (levels is null || !admin.HoldsEvery(levels.Model))
        {
            levels = null;
            refusal = AdminOutcome.LevelsChanged;
            return false;
        }

        refusal = default;
        return true;
    }

    /// <summary>
    /// Puts back the newest version of a whole file of the team that the admin key sealed, <c>levels.json</c>,
    /// <c>settings.json</c> or a template, so that every copy takes it (M4.16c, decided by the user): at a version that no sealed
    /// version that a copy may keep is above, as a Kiler takes the one with the highest number (M4.16a). Nothing is written
    /// while it is the file on the share. Else, in at most two writes:
    /// <list type="number">
    /// <item>A change outside Kiler of the file that the copy lists for a restore (edited in place, at a version out of order,
    /// damaged, or gone) goes back first: its last good bytes, as they are, at their version (<see cref="Team.WriteBack"/>),
    /// so every copy with the same bytes takes them as good again. When they are the sealed version, it is put back.</item>
    /// <item>When the sealed version is still not the file on the share, as it is in the history of the copy under a newer
    /// version that is not sealed, its model is sealed at the version after the one on the share and written over it
    /// (<c>Replace</c>), which is above every version that a copy keeps.</item>
    /// </list>
    /// When the first write is done and the second is not, the share keeps a version that every copy knows, and the next put
    /// back takes the second step alone. Refused: a file without a sealed version (<see cref="AdminOutcome.NoSealedVersion"/>);
    /// a write back of a version that the history of the share has a later one of, which other Kilers wrote
    /// (<see cref="AdminOutcome.Behind"/>); and a file on the share below the sealed version, as after the copy forgot its
    /// change outside Kiler, which a write cannot pass (<see cref="AdminOutcome.SealedAbove"/>); and a file on the share at
    /// <see cref="MaxPutBackVersion"/> or above, whose next version someone could make the newest for good
    /// (<see cref="AdminOutcome.VersionTooHigh"/>). The sealed model is sealed again with the members that this Kiler knows
    /// (M4.11).
    /// </summary>
    /// <param name="admin">The admin's session, as for every action.</param>
    /// <param name="team">The team, which writes.</param>
    /// <param name="key">The document of the file.</param>
    /// <param name="newestOf">The newest version that a public key verifies (<see cref="TeamFiles.SealedLevels"/>).</param>
    /// <param name="onShareOf">The file on the share as the team has it.</param>
    /// <param name="seal">The model sealed by the admin key for a version.</param>
    /// <param name="replace">The write of a model over a version, through the team.</param>
    /// <exception cref="SessionLockedException">The session was locked before or while it sealed.</exception>
    private static AdminResult PutBack<T>(
        Session admin,
        Team team,
        DocumentKey key,
        Func<TeamFiles, string, SealedFile<T>?> newestOf,
        Func<TeamFiles, TeamFile<T>?> onShareOf,
        Func<T, AdminKey, int, T> seal,
        Func<T, int, WriteResult> replace)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(team);
        var files = team.Files;
        if (!TryLevels(admin, files, out _, out var refusal))
        {
            return new(refusal);
        }

        // HoldsAdminKey, which TryLevels checked, means a public key.
        var publicKey = admin.AdminPublicKey!;
        if (newestOf(files, publicKey) is not { } newest)
        {
            return new(AdminOutcome.NoSealedVersion);
        }

        if (!newest.OnShare && team.ChangeOutside(key) is { } change)
        {
            if (WriteBack(team, change) is { Outcome: not AdminOutcome.Done } notWrittenBack)
            {
                return notWrittenBack;
            }

            // The version kept apart is now the file on the share, and the sealed one is the same or in the history.
            files = team.Files;
            newest = newestOf(files, publicKey) ?? newest;
        }

        if (newest.OnShare)
        {
            return new(AdminOutcome.Done, Version: newest.Version);
        }

        // A file on the share that does not fit its model has a version all the same; one damaged or gone has none, as a load
        // has given it and the copy has not reported it yet (a file gone is reported some 30 s later): try again then.
        if (onShareOf(files) is not { Version: { } version })
        {
            return new(AdminOutcome.Changed);
        }

        if (version < newest.Version)
        {
            return new(AdminOutcome.SealedAbove);
        }

        if (version >= MaxPutBackVersion)
        {
            return new(AdminOutcome.VersionTooHigh);
        }

        var put = admin.UseAdminKey(adminKey => seal(newest.Model, adminKey, version + 1));
        return Write(() => replace(put, version), version, new(AdminOutcome.Done, Version: version + 1));
    }

    /// <summary>The write back of the first step of <see cref="PutBack{T}"/>: <see cref="AdminOutcome.Done"/> when it is written, else why not.</summary>
    private static AdminResult WriteBack(Team team, OutsideChange change)
    {
        WriteResult written;
        try
        {
            written = team.WriteBack(change);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A share that cannot be reached before a load has said so (core.md, "Calling the layer").
            return new(AdminOutcome.NotWritten);
        }

        return written.Outcome switch
        {
            WriteOutcome.Written => new(AdminOutcome.Done),
            WriteOutcome.Behind => new(AdminOutcome.Behind),
            WriteOutcome.Busy => new(AdminOutcome.Busy),
            WriteOutcome.Offline => new(AdminOutcome.Offline),

            // The change is no longer as the copy listed it, its last good bytes have gone, or a file is at the name of a gone
            // one: the team has not followed the share yet.
            WriteOutcome.NotListed or WriteOutcome.Missing or WriteOutcome.Exists => new(AdminOutcome.Changed),
            _ => new(AdminOutcome.NotWritten),
        };
    }

    /// <summary>The user file of <paramref name="account"/> that fits its model, and its version; else why the action cannot change it.</summary>
    private static bool TryUser(Session admin, TeamFiles files, string account, [NotNullWhen(true)] out UserFile? user, out int version, out AdminOutcome refusal)
    {
        ArgumentNullException.ThrowIfNull(account);
        user = null;
        version = 0;
        if (string.Equals(account, admin.Account, StringComparison.Ordinal))
        {
            refusal = AdminOutcome.OwnAccount;
            return false;
        }

        if (!files.Users.TryGetValue(account, out var file))
        {
            refusal = AdminOutcome.NoUser;
            return false;
        }

        if (!file.IsValid)
        {
            refusal = AdminOutcome.Unreadable;
            return false;
        }

        user = file.Model;
        version = file.Version!.Value;
        refusal = default;
        return true;
    }

    /// <summary>Why <paramref name="level"/> cannot be the level of a user: level 0 has no key, so its file could not sign in.</summary>
    private static string? LevelInvalid(int level, LevelsFile levels) =>
        level >= 1 && level <= levels.Top ? null : $"level is not from 1 to {levels.Top}.";

    /// <summary>Whether the admin key of the session sealed the rights of <paramref name="user"/>; <see cref="TryLevels"/> has checked that it holds one.</summary>
    private static bool IsSealed(Session admin, UserFile user) => user.IsSealedBy(admin.AdminPublicKey!);

    /// <summary><paramref name="user"/> sealed by the admin key of the session.</summary>
    /// <exception cref="SessionLockedException">The session was locked before or while it sealed.</exception>
    private static UserFile Seal(Session admin, UserFile user) => admin.UseAdminKey(user.Sealed);

    private static AdminResult Write(Func<WriteResult> write, int? version, AdminResult done)
    {
        WriteResult written;
        try
        {
            written = write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A share that cannot be reached before a load has said so (core.md, "Calling the layer").
            return new(AdminOutcome.NotWritten);
        }

        return written.Outcome switch
        {
            WriteOutcome.Written => done,
            WriteOutcome.Exists => new(AdminOutcome.Exists),
            WriteOutcome.Offline => new(AdminOutcome.Offline),
            WriteOutcome.Busy => new(AdminOutcome.Busy),

            // The slot of the version is in the way: another write of it is under way, or a crash left it (core.md).
            WriteOutcome.Conflict when version is not null && written.OnDisk?.Version == version => new(AdminOutcome.Busy),

            // Another version, or the file has gone or is damaged: the team has not followed the share yet.
            WriteOutcome.Conflict or WriteOutcome.Missing or WriteOutcome.Damaged => new(AdminOutcome.Changed),
            _ => new(AdminOutcome.NotWritten),
        };
    }
}

/// <summary>How an admin action ended (<see cref="AdminActions"/>).</summary>
public enum AdminOutcome
{
    /// <summary>The file is written, or was as the action would make it.</summary>
    Done,

    /// <summary>A value of the request does not fit; <see cref="AdminResult.Invalid"/> says why.</summary>
    Invalid,

    /// <summary>The account is the admin's own: another admin changes it (decided by the user in M4.6).</summary>
    OwnAccount,

    /// <summary>The account has no user file.</summary>
    NoUser,

    /// <summary>The user file is damaged or does not fit its model, so the action cannot keep what it holds.</summary>
    Unreadable,

    /// <summary>A new user whose account has a user file, or had one: its history is there (M2.5).</summary>
    Exists,

    /// <summary>A change of an admin's level below the top level: the admin right goes first (decided by the user in M4.6).</summary>
    AdminLevel,

    /// <summary><c>levels.json</c> is missing, does not fit, or has other checks than the keys of the admin verified against: the admin signs in again.</summary>
    LevelsChanged,

    /// <summary>
    /// The session holds no admin key, the private key that seals what an admin action writes (M4.14): the user file of the
    /// sign-in has none, or it did not unlock. Another admin gives a new temporary password.
    /// </summary>
    NoAdminKey,

    /// <summary>
    /// A change of the rights that keeps the level and the keys of a user file whose seal does not verify by the admin key,
    /// or the admin right for such a file that says <c>isAdmin</c> itself (M4.14): a new temporary password, which sets the
    /// level and makes the user a reader, seals the file first.
    /// </summary>
    UserNotSealed,

    /// <summary>
    /// A rename of a <c>levels.json</c> whose seal does not verify by the admin key (M4.14), or while the newest sealed version
    /// is not the file on the share (M4.16a): its sealed version is put back first, so the rename does not seal what someone
    /// changed in it, and every Kiler takes it.
    /// </summary>
    LevelsNotSealed,

    /// <summary>
    /// A put back of a file of which neither the share nor the local copy has a version that the admin key sealed (M4.16c), or
    /// of a template that neither has: there is nothing to put back.
    /// </summary>
    NoSealedVersion,

    /// <summary>
    /// A put back whose write back met a version in the history of the share after the one that it writes back
    /// (<see cref="WriteOutcome.Behind"/>, M4.16c): other Kilers wrote versions that the local copy did not see, which it
    /// would hide. An admin whose copy saw them puts it back.
    /// </summary>
    Behind,

    /// <summary>
    /// A put back over a file on the share whose version is below the sealed version, without a change outside Kiler that the
    /// copy lists (M4.16c), as after it forgot one: a write makes only the version after the one on the share, which would
    /// stay below the sealed version that the copies keep. Someone copies the sealed version back by hand.
    /// </summary>
    SealedAbove,

    /// <summary>
    /// A put back over a file on the share whose version leaves no version up to <see cref="AdminActions.MaxPutBackVersion"/>
    /// to seal (M4.16c): someone set it, and a sealed version at the end of the range would stay the newest for good. Someone
    /// copies the sealed version back by hand.
    /// </summary>
    VersionTooHigh,

    /// <summary>The file has changed on the share, and the team has not followed it yet: the page reads it again.</summary>
    Changed,

    /// <summary>Another write of the file is under way, or a file of it is held: the action can be tried again in a moment.</summary>
    Busy,

    /// <summary>The shared folder cannot be reached (<see cref="WriteOutcome.Offline"/>): the action can be made once it is back.</summary>
    Offline,

    /// <summary>The file could not be written: the share did not answer or refused it, or its version has no next one.</summary>
    NotWritten,
}

/// <param name="Outcome">How the action ended.</param>
/// <param name="Invalid">Why a value does not fit, for the page, with <see cref="AdminOutcome.Invalid"/>; else null.</param>
/// <param name="User">The user file as the action left it; null for the rename of a level and for a refusal.</param>
/// <param name="TemporaryPassword">
/// The temporary password that the action made, for its answer only, once (kiler-crypto, "Passwords"); null when it gave none.
/// </param>
/// <param name="Levels"><c>levels.json</c> as the rename of a level left it; null for the other actions and for a refusal.</param>
/// <param name="Version">The version of the sealed file on the share after a put back (M4.16c); null for the other actions and for a refusal.</param>
public sealed record AdminResult(
    AdminOutcome Outcome, string? Invalid = null, UserFile? User = null, string? TemporaryPassword = null, LevelsFile? Levels = null, int? Version = null)
{
    /// <summary>The name of the type: a record prints its properties, and this one holds a password (SKILL.md, "Style").</summary>
    public override string ToString() => nameof(AdminResult);
}
