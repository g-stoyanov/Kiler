using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Kiler.Core;

namespace Kiler.App;

/// <summary>
/// The accounts of the owners of the files through Windows (M4.17, <see cref="IOwnerAccounts"/>): <c>LookupAccountSidW</c>,
/// which gives the kind of a SID with its name, so only a user's gives an account, never a group or a system account (decided
/// by the user in M4.17, over <see cref="SecurityIdentifier.Translate"/> of the decision, which makes the same lookup and drops
/// the kind: it gave <c>NT AUTHORITY\SYSTEM</c>, <c>Everyone</c> and <c>NT SERVICE\TrustedInstaller</c>, each a name that
/// <see cref="AccountName.From"/> takes). Kept by SID, as a team has few owners: an account for the run, and an owner unknown
/// for <see cref="RetryAfter"/>, so a domain controller that cannot be reached for a while (no VPN) leaves no "owner unknown"
/// for the whole run, and a slow lookup is not made again at each request (decided by the user in M4.17). Requests that ask
/// for an owner not kept at the same moment each look it up, as a request waits for its own lookup only.
/// </summary>
internal sealed partial class WindowsOwners : IOwnerAccounts
{
    /// <summary>How long an owner without an account is kept before Windows is asked again (decided by the user in M4.17).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// About the owners kept at most, as lookups at the same moment can each add one past it; past them, a new one is looked up
    /// each time. Only someone who may give a file any owner (an admin of the file server) can make many, and the local copy
    /// keeps what the share had.
    /// </summary>
    internal const int MaxKept = 1000;

    /// <summary><c>SidTypeUser</c> of <c>SID_NAME_USE</c>.</summary>
    private const int SidTypeUser = 1;

    private const int InsufficientBuffer = 122;

    /// <summary>
    /// The first size of the buffers of the name and the domain, in characters with the null at the end: an account has at most
    /// <see cref="Storage.StorageName.MaxLength"/>, and the name of a domain 255.
    /// </summary>
    private const uint FirstSize = 256;

    /// <summary>The largest buffer that a second try takes: a longer name is no account.</summary>
    private const uint MaxSize = 1024;

    private readonly ConcurrentDictionary<string, Kept> _kept = new(StringComparer.Ordinal);
    private readonly Func<SecurityIdentifier, string?> _lookup;
    private readonly TimeProvider _time;

    /// <param name="known">Whether the owners tell who wrote a file (<see cref="Known"/>).</param>
    /// <param name="time">The clock of <see cref="RetryAfter"/>.</param>
    /// <param name="lookup">The account of a SID; the tests give a fake that counts the lookups.</param>
    internal WindowsOwners(bool known, TimeProvider time, Func<SecurityIdentifier, string?> lookup)
    {
        Known = known;
        _time = time;
        _lookup = lookup;
    }

    public bool Known { get; }

    /// <summary>
    /// The owners of a start: through Windows, but none with <c>--account</c> (<see cref="StartOptions.Account"/>), as the demo
    /// and the tests run every user under one Windows account.
    /// </summary>
    public static WindowsOwners For(string? account, TimeProvider time) => new(account is null, time, Lookup);

    public string? AccountOf(string? owner)
    {
        if (!Known || owner is null)
        {
            return null;
        }

        var now = _time.GetUtcNow();
        // A clock put back asks again at once.
        if (_kept.TryGetValue(owner, out var kept) && (kept.Account is not null || (now >= kept.At && now - kept.At < RetryAfter)))
        {
            return kept.Account;
        }

        var account = Translate(owner);
        if (_kept.Count < MaxKept || _kept.ContainsKey(owner))
        {
            _kept[owner] = new Kept(account, now);
        }

        return account;
    }

    /// <summary>The account of the user of a SID, as <c>LookupAccountSidW</c> names them; <c>null</c> for every other SID.</summary>
    internal static unsafe string? Lookup(SecurityIdentifier sid)
    {
        var binary = new byte[sid.BinaryLength];
        sid.GetBinaryForm(binary, 0);
        uint nameSize = FirstSize;
        uint domainSize = FirstSize;
        for (var tries = 0; tries < 2; tries++)
        {
            var name = new char[nameSize];
            var domain = new char[domainSize];
            bool found;
            int use;
            fixed (byte* sidBytes = binary)
            fixed (char* namePart = name)
            fixed (char* domainPart = domain)
            {
                found = LookupAccountSid(null, sidBytes, namePart, ref nameSize, domainPart, ref domainSize, out use);
            }

            if (found)
            {
                var end = name.AsSpan().IndexOf('\0');
                return use == SidTypeUser && end >= 0 ? AccountName.From(new string(name, 0, end)) : null;
            }

            // Only a buffer too small is tried again, once, with the sizes that the lookup asks for. Any other failure, such
            // as a SID that no account has or a domain controller that cannot be reached, gives none.
            if (Marshal.GetLastPInvokeError() != InsufficientBuffer || nameSize > MaxSize || domainSize > MaxSize)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>The account of an owner as the layer gives it, a SID string; <c>null</c> for a text that is not a SID.</summary>
    private string? Translate(string owner)
    {
        SecurityIdentifier sid;
        try
        {
            sid = new SecurityIdentifier(owner);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception)
        {
            return null;
        }

        return _lookup(sid);
    }

    [LibraryImport("advapi32.dll", EntryPoint = "LookupAccountSidW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool LookupAccountSid(
        char* systemName, byte* sid, char* name, ref uint nameSize, char* domain, ref uint domainSize, out int use);

    /// <summary>What a lookup gave, and when.</summary>
    private readonly record struct Kept(string? Account, DateTimeOffset At);
}
