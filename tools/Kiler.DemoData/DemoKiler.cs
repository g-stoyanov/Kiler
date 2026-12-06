using Kiler.Core;
using Kiler.Storage;
using Microsoft.Win32.SafeHandles;

namespace Kiler.DemoData;

/// <summary>
/// The made-up Kiler of the demo data (PLAN M8 step 4, M4.10): the levels Public, Internal, Confidential and Secret,
/// settings with guest mode, an admin and three users with demo passwords, one of whom wrote the editor right into their own
/// user file, the alert of the demo (M4.20), and the stashes and records of <see cref="DemoRecords"/> (M5.5). It is made
/// through the code of the wizard, of the admin screens and of an editor, so it opens and decrypts as a Kiler that a team
/// made. Nothing in it is real (CLAUDE.md, "Data and the public repo").
/// </summary>
internal static class DemoKiler
{
    public const bool GuestMode = true;

    public const int AutoLockMinutes = 30;

    /// <summary>The names of the levels 0 to the top level.</summary>
    public static IReadOnlyList<string> LevelNames { get; } = ["Public", "Internal", "Confidential", "Secret"];

    /// <summary>The first admin, whom the wizard's code makes, at the top level.</summary>
    public static DemoUser Admin { get; } = new("demo.admin", "Demo Admin", Level: 3, CanEdit: true, IsAdmin: true, "admin-demo");

    /// <summary>The editor, below the top level, who makes some of the stashes and records (M5.5).</summary>
    public static DemoUser Editor { get; } = new("demo.editor", "Demo Editor", Level: 2, CanEdit: true, IsAdmin: false, "editor-demo");

    /// <summary>The reader, at level 1, with no right but to read.</summary>
    public static DemoUser Reader { get; } = new("demo.reader", "Demo Reader", Level: 1, CanEdit: false, IsAdmin: false, "reader-demo");

    /// <summary>
    /// The visitor, a reader who wrote the editor right into their own user file outside Kiler (M4.20), as anyone who can
    /// write the shared folder can: the file is no longer sealed, so the visitor signs in as a reader with the banner of the
    /// page, and an admin sees the alert (M4.15, M4.19a).
    /// </summary>
    public static DemoUser Visitor { get; } = new("demo.visitor", "Demo Visitor", Level: 1, CanEdit: false, IsAdmin: false, "visitor-demo", WroteCanEdit: true);

    /// <summary>The demo users, the admin first; the others the admin makes.</summary>
    public static IReadOnlyList<DemoUser> Users { get; } =
    [
        Admin,
        Editor,
        Reader,
        Visitor,
    ];

    /// <summary>
    /// Writes the demo Kiler into <paramref name="dataFolder"/>, which <see cref="DataFolder.Create"/> makes: a new folder, or
    /// one with only the empty folders of a data folder. The documents are written through a local copy in
    /// <paramref name="workFolder"/>, an empty folder that the caller deletes afterwards; Kiler makes a copy of its own at its
    /// first start on the data folder. The recovery key is not kept, as nothing restores with it before the exam. PBKDF2 runs
    /// three times for the levels and the admin, three times for each other user (core.md, the M4.6 note), and once more for
    /// the editor, who signs in with the demo password to make the records of <see cref="DemoRecords"/>, the volume mode's
    /// too with <paramref name="volume"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">A step did not end as it should; the message says which.</exception>
    public static void Make(string dataFolder, string workFolder, bool volume = false)
    {
        var time = TimeProvider.System;
        var copy = DataCopy.Open(DataFolder.Create(dataFolder, new NoOwners()), workFolder, time);
        var made = NewKiler.Make(Admin.Account, LevelNames, Admin.DisplayName, Admin.Password, GuestMode, AutoLockMinutes).Write(copy);
        if (made.Outcome != NewKilerOutcome.Made)
        {
            throw new InvalidOperationException($"The demo Kiler was not written ({made.Outcome}): {made.Failure}");
        }

        var team = new Team(copy);
        using var admin = SignInAs(team, Admin.Account, Admin.Password);
        foreach (var user in Users.Where(user => user != Admin))
        {
            var added = AdminActions.NewUser(admin, team, user.Account, user.DisplayName, user.Level, user.CanEdit);
            if (added is not { Outcome: AdminOutcome.Done, TemporaryPassword: { } temporary })
            {
                throw new InvalidOperationException($"{user.Account} was not made: {added.Outcome}.");
            }

            // The forced change of the temporary password, so the demo user signs in with their demo password and no change.
            using var session = SignInAs(team, user.Account, temporary);
            var changed = PasswordChange.Run(session, team, current: null, user.Password);
            if (changed != PasswordChangeOutcome.Changed)
            {
                throw new InvalidOperationException($"The password of {user.Account} was not changed: {changed}.");
            }

            if (user.WroteCanEdit)
            {
                WriteCanEdit(team, user.Account);
            }
        }

        // The stashes and records, through the code of an editor (M5.4). Records takes the sessions of the authors in each
        // action, so a CurrentSession that is never started serves: a Start would lock the session before it.
        using var editor = SignInAs(team, Editor.Account, Editor.Password);
        using var current = new CurrentSession();
        using var records = new Records(copy, team, current);
        DemoRecords.Write(records, team.Files, [admin, editor], volume, time);
    }

    /// <summary>
    /// Writes <c>canEdit</c> into the user file of <paramref name="account"/>, as its user would by hand (M4.20): the model
    /// made anew has no <c>stamp</c>, so the file is not sealed, and its rights do not count (M4.15).
    /// </summary>
    private static void WriteCanEdit(Team team, string account)
    {
        var file = team.Files.Users[account];
        if (file is not { Model: { } user, Version: { } version })
        {
            throw new InvalidOperationException($"The user file of {account} cannot be read: {file.Invalid}");
        }

        var raised = new UserFile(user.Account, user.DisplayName, user.Level, canEdit: true, user.IsAdmin, user.MustChangePassword, user.Keys);
        var written = team.Replace(raised, version);
        if (written.Outcome != WriteOutcome.Written)
        {
            throw new InvalidOperationException($"The editor right was not written into the file of {account}: {written.Outcome}.");
        }
    }

    private static Session SignInAs(Team team, string account, string password) =>
        SignIn.TryStart(team.Files, account, password, out var session, out var refusal)
            ? session
            : throw new InvalidOperationException($"{account} did not sign in: {refusal}.");

    /// <summary>No owners: the copy that writes the demo data is deleted, and Kiler reads the owners at its own first load.</summary>
    private sealed class NoOwners : IFileOwner
    {
        public string? Of(SafeFileHandle file) => null;
    }
}

/// <summary>
/// A demo user and their demo password, which the README gives (PLAN M8 step 6): the account, the id of the user file,
/// which <c>--account</c> takes, and the level, whose keys from 1 the user gets. <see cref="CanEdit"/> and
/// <see cref="IsAdmin"/> are the rights that the session gets; <see cref="WroteCanEdit"/> says that the user wrote the editor
/// right into their own file, which is then not sealed (M4.20).
/// </summary>
internal sealed record DemoUser(string Account, string DisplayName, int Level, bool CanEdit, bool IsAdmin, string Password, bool WroteCanEdit = false)
{
    /// <summary>The account: a record prints its properties, and this one holds a password (SKILL.md, "Style").</summary>
    public override string ToString() => Account;
}
