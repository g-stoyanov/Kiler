using Kiler.Core;

namespace Kiler.App.Tests;

/// <summary>
/// The accounts of the owners of a test (M4.18a), in place of <see cref="WindowsOwners"/>: every owner is
/// <paramref name="account"/>, as every file of a test has the owner of the account that runs it; none while not
/// <paramref name="known"/>, as with <c>--account</c>.
/// </summary>
internal sealed class FakeOwners(string? account, bool known) : IOwnerAccounts
{
    /// <summary>Owners not known, as with <c>--account</c>: no marks by the owner, so a test of something else gets none.</summary>
    public static FakeOwners NotKnown { get; } = new(null, known: false);

    public bool Known => known;

    public string? AccountOf(string? owner) => known && owner is not null ? account : null;
}
