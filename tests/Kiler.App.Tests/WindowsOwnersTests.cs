using System.Security.Principal;
using Kiler.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Kiler.App.Tests;

/// <summary>
/// The accounts of the owners of the files through Windows (M4.17, the decision "The owner of a file"): only a user's SID gives
/// an account, as the sign-in makes it, and every other owner is unknown, a group or a system account too (decided by the user
/// in M4.17); with <c>--account</c> every owner is. Kept by SID: an account for the run, an owner unknown for
/// <see cref="WindowsOwners.RetryAfter"/>.
/// </summary>
public sealed class WindowsOwnersTests
{
    /// <summary>The start of made-up SIDs of a domain that does not exist.</summary>
    private const string MadeUp = "S-1-5-21-1000-2000-3000-";

    private readonly Clock _clock = new();
    private readonly List<string> _lookedUp = [];

    [Fact]
    public void TheSidOfTheCurrentUser_GivesItsAccount_AsTheSignInMakesIt()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var account = new WindowsAccount(null).Name;
        Assert.SkipWhen(account is null, "The Windows user name of this machine cannot be an account.");

        var owners = WindowsOwners.For(null, TimeProvider.System);

        Assert.True(owners.Known);
        Assert.Equal(account, owners.AccountOf(identity.User!.Value));
    }

    /// <summary>
    /// A group or a system account is no user, though <c>SecurityIdentifier.Translate</c> names each of them, and all but the
    /// last two with a name that can be an account: <c>administrators</c>, <c>users</c>, <c>system</c>, <c>everyone</c> and
    /// <c>trustedinstaller</c>.
    /// </summary>
    [Theory]
    [InlineData("S-1-5-32-544")]
    [InlineData("S-1-5-32-545")]
    [InlineData("S-1-5-18")]
    [InlineData("S-1-1-0")]
    [InlineData("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")]
    [InlineData("S-1-5-11")]
    [InlineData("S-1-5-19")]
    public void AGroupOrASystemAccount_GivesNone(string owner)
    {
        Assert.Null(WindowsOwners.For(null, TimeProvider.System).AccountOf(owner));
    }

    [Theory]
    [InlineData(MadeUp + "1001")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a sid")]
    [InlineData("S-1-5-21-x")]
    [InlineData("S-1")]
    public void AnOwnerThatDoesNotTranslate_CouldNotBeRead_OrIsNoSid_GivesNone(string? owner)
    {
        Assert.Null(WindowsOwners.For(null, TimeProvider.System).AccountOf(owner));
    }

    [Fact]
    public void WithAccount_NoOwnerGivesAnAccount_NotEvenTheCurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();

        var owners = WindowsOwners.For("demo.user", TimeProvider.System);

        Assert.False(owners.Known);
        Assert.Null(owners.AccountOf(identity.User!.Value));
    }

    [Fact]
    public async Task TheHost_HasTheOwnersOfWindows_AndNoneWithAccount()
    {
        await using var plain = KilerHost.Build(new StartOptions(), account: new FakeAccount(MadeUpKiler.Admin));
        await using var withAccount = KilerHost.Build(new StartOptions { Account = MadeUpKiler.Admin }, account: new FakeAccount(MadeUpKiler.Admin));

        Assert.True(plain.Services.GetRequiredService<IOwnerAccounts>().Known);
        Assert.False(withAccount.Services.GetRequiredService<IOwnerAccounts>().Known);
    }

    [Fact]
    public void WithAccount_NothingIsLookedUp()
    {
        var owners = new WindowsOwners(known: false, _clock, Lookup(_ => "demo.user"));

        Assert.Null(owners.AccountOf(MadeUp + "1001"));
        Assert.Empty(_lookedUp);
    }

    [Fact]
    public void AnAccount_IsKeptForTheRun()
    {
        var owners = new WindowsOwners(known: true, _clock, Lookup(_ => "demo.user"));

        Assert.Equal("demo.user", owners.AccountOf(MadeUp + "1001"));
        _clock.Now += TimeSpan.FromDays(1);

        Assert.Equal("demo.user", owners.AccountOf(MadeUp + "1001"));
        Assert.Equal([MadeUp + "1001"], _lookedUp);
    }

    [Fact]
    public void AnOwnerWithoutAnAccount_IsLookedUpAgain_OnlyOnceItHasBeenKeptForTenMinutes()
    {
        string? answer = null;
        var owners = new WindowsOwners(known: true, _clock, Lookup(_ => answer));

        Assert.Null(owners.AccountOf(MadeUp + "1001"));
        answer = "demo.user";
        _clock.Now += WindowsOwners.RetryAfter - TimeSpan.FromTicks(1);
        Assert.Null(owners.AccountOf(MadeUp + "1001"));
        Assert.Single(_lookedUp);

        _clock.Now += TimeSpan.FromTicks(1);
        Assert.Equal("demo.user", owners.AccountOf(MadeUp + "1001"));
        Assert.Equal(2, _lookedUp.Count);
    }

    [Fact]
    public void AnOwnerWithoutAnAccount_IsLookedUpAgainAtOnce_WhenTheClockWasPutBack()
    {
        var owners = new WindowsOwners(known: true, _clock, Lookup(_ => null));

        owners.AccountOf(MadeUp + "1001");
        _clock.Now -= TimeSpan.FromSeconds(1);
        owners.AccountOf(MadeUp + "1001");

        Assert.Equal(2, _lookedUp.Count);
    }

    [Fact]
    public void PastTheOwnersItKeeps_ANewOneIsLookedUpEachTime_AndThoseKeptStay()
    {
        var owners = new WindowsOwners(known: true, _clock, Lookup(_ => "demo.user"));
        for (var i = 0; i < WindowsOwners.MaxKept; i++)
        {
            owners.AccountOf(MadeUp + i);
        }

        _lookedUp.Clear();
        var past = MadeUp + WindowsOwners.MaxKept;

        Assert.Equal("demo.user", owners.AccountOf(MadeUp + "0"));
        Assert.Equal("demo.user", owners.AccountOf(past));
        Assert.Equal("demo.user", owners.AccountOf(past));
        Assert.Equal([past, past], _lookedUp);
    }

    /// <summary>A lookup that gives the answer and counts the SIDs it was asked for.</summary>
    private Func<SecurityIdentifier, string?> Lookup(Func<string, string?> answer) => sid =>
    {
        _lookedUp.Add(sid.Value);
        return answer(sid.Value);
    };

    /// <summary>A clock that can be put back, which <c>FakeTimeProvider</c> refuses.</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
