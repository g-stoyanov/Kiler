using Kiler.Storage;

namespace Kiler.Core;

/// <summary>
/// The account of the owner of a file (M4.17, the decision "The owner of a file" in <c>docs/tasks/M4.md</c>): the owner that the
/// data layer reads as a SID string (<see cref="IFileOwner"/>) becomes the name of a user through Windows, and an account by
/// <see cref="AccountName.From"/>, as at the sign-in, so the marks of an admin (M4.18) compare it with the author of a file.
/// Kiler.App implements it; the tests use a fake.
/// </summary>
public interface IOwnerAccounts
{
    /// <summary>
    /// Whether the owners tell who wrote a file: <c>false</c> for a start with <c>--account</c>, as the demo and the tests run
    /// every user under one Windows account, so there are no marks by the owner, only those by the seal.
    /// </summary>
    bool Known { get; }

    /// <summary>
    /// The account of an owner. <c>null</c> is "owner unknown", never equal to an account: an owner that could not be read
    /// (<c>null</c>), a text that is not a SID, a SID that is not a user's (a group, such as <c>BUILTIN\Administrators</c> or
    /// <c>Everyone</c>, a system account, such as <c>SYSTEM</c>, a computer or a deleted account, decided by the user in M4.17),
    /// one that Windows cannot translate now, and a name that is not an account; and every owner while not
    /// <see cref="Known"/>. It never throws for that, and is safe across threads.
    /// </summary>
    string? AccountOf(string? owner);
}
