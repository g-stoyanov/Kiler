using Kiler.Core;
using Kiler.Storage;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Kiler.App;

/// <summary>A mark of a file as the page shows it (docs/api.md, "Mark"; <see cref="Mark"/>).</summary>
/// <param name="Reason"><c>invalid</c>, <c>notSealed</c>, <c>olderSealed</c>, <c>ownerNotAllowed</c>, <c>ownerNotEditor</c>, <c>ownerUnknown</c> or <c>changedOutside</c>.</param>
/// <param name="Owner">The account of the owner of <c>ownerNotAllowed</c> and <c>ownerNotEditor</c>.</param>
/// <param name="Outside">How the file of <c>changedOutside</c> was changed: <c>gone</c>, <c>damaged</c>, <c>editedInPlace</c> or <c>outOfOrder</c>.</param>
/// <param name="LastGood">The version of the last good bytes that the local copy keeps, for <c>changedOutside</c>.</param>
/// <param name="Invalid">Why the file of <c>invalid</c> does not fit.</param>
internal sealed record MarkResponse(string Reason, string? Owner, string? Outside, int? LastGood, string? Invalid)
{
    public static MarkResponse Of(Mark mark) =>
        new(NameOf(mark.Reason), mark.Owner, mark.Outside is { } outside ? NameOf(outside) : null, mark.LastGood, mark.Invalid);

    public static IReadOnlyList<MarkResponse> Of(IEnumerable<Mark> marks) => [.. marks.Select(Of)];

    private static string NameOf(MarkReason reason) => reason switch
    {
        MarkReason.Invalid => "invalid",
        MarkReason.NotSealed => "notSealed",
        MarkReason.OlderSealed => "olderSealed",
        MarkReason.OwnerNotAllowed => "ownerNotAllowed",
        MarkReason.OwnerNotEditor => "ownerNotEditor",
        MarkReason.OwnerUnknown => "ownerUnknown",
        MarkReason.ChangedOutside => "changedOutside",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "A mark of no name."),
    };

    private static string NameOf(OutsideReason outside) => outside switch
    {
        OutsideReason.Gone => "gone",
        OutsideReason.Damaged => "damaged",
        OutsideReason.EditedInPlace => "editedInPlace",
        OutsideReason.OutOfOrder => "outOfOrder",
        _ => throw new ArgumentOutOfRangeException(nameof(outside), outside, "A change outside Kiler of no name."),
    };
}

/// <param name="Version">The newest version that the admin key sealed, which Kiler takes.</param>
/// <param name="OnShare">Whether it is the file on the shared folder; while not, the put back writes it there.</param>
internal sealed record SealedVersionResponse(int Version, bool OnShare);

/// <summary>A file with marks as the Alerts screen shows it (docs/api.md, <c>GET /api/admin/alerts</c>; <see cref="Alert"/>).</summary>
/// <param name="File"><c>levels</c>, <c>settings</c>, <c>user</c>, <c>template</c>, <c>stash</c> or <c>record</c>.</param>
/// <param name="Id">The account, or the id of the template, stash or record; null for <c>levels</c> and <c>settings</c>.</param>
/// <param name="InTrash">Whether it is the file in the trash.</param>
/// <param name="Name">The display name of a user, the name of a template, stash or record; null for one that does not fit or is gone.</param>
/// <param name="Sealed">For <c>levels</c>, <c>settings</c> and <c>template</c>, the newest sealed version, which Kiler takes; null without one, and for the others.</param>
/// <param name="Marks">The marks of the file.</param>
internal sealed record AlertResponse(string File, string? Id, bool InTrash, string? Name, SealedVersionResponse? Sealed, IReadOnlyList<MarkResponse> Marks)
{
    public static AlertResponse Of(Alert alert) =>
        new(
            NameOf(alert.File),
            alert.Id,
            alert.InTrash,
            alert.Name,
            alert.Sealed is { } newest ? new SealedVersionResponse(newest.Version, newest.OnShare) : null,
            MarkResponse.Of(alert.Marks));

    private static string NameOf(MarkedFile file) => file switch
    {
        MarkedFile.Levels => "levels",
        MarkedFile.Settings => "settings",
        MarkedFile.User => "user",
        MarkedFile.Template => "template",
        MarkedFile.Stash => "stash",
        MarkedFile.Record => "record",
        _ => throw new ArgumentOutOfRangeException(nameof(file), file, "A kind of file of no name."),
    };
}

/// <param name="Alerts">The files with marks, in the order of <see cref="Marks.Alerts"/>.</param>
/// <param name="Count">The number of the files, for the link "Alerts (n)".</param>
internal sealed record AlertsResponse(IReadOnlyList<AlertResponse> Alerts, int Count);

/// <summary>
/// <c>GET /api/admin/alerts</c> (M4.18a, docs/api.md): the files that an admin should look at, each with its marks
/// (<see cref="Marks"/>), over the files of the team, the records of the admin's session and the changes outside Kiler that the
/// local copy lists, read once. It needs an admin, and answers from the local copy, offline too.
/// </summary>
internal static class AlertsApi
{
    public static void Map(IEndpointRouteBuilder endpoints, KilerData data, IOwnerAccounts owners) =>
        endpoints.MapGet("/api/admin/alerts", (HttpContext context) => Alerts(context, data, owners)).Needs(Need.Admin);

    /// <summary>
    /// The marks of <paramref name="admin"/> over <paramref name="files"/>, the files that the request read once, and the
    /// changes outside Kiler that the local copy lists now; also for the users list (<see cref="AdminApi"/>). The copy is open
    /// whenever the files are there, so a copy that is not there lists none.
    /// </summary>
    public static Marks MarksOf(Session admin, TeamFiles files, KilerData data, IOwnerAccounts owners) =>
        Marks.For(admin, files, data.Copy?.ToRestore() ?? [], owners)
        ?? throw new InvalidOperationException("Need.Admin let through a session that is not an admin's.");

    private static Results<Ok<AlertsResponse>, Conflict<ErrorResponse>> Alerts(HttpContext context, KilerData data, IOwnerAccounts owners)
    {
        // Need.Admin lets no request through without the session of an admin.
        var admin = AccessRules.SessionOf(context) ?? throw new InvalidOperationException("The alerts have no session.");
        if (data.Files is not { } files || data.Records is not { } records)
        {
            return TypedResults.Conflict(new ErrorResponse(SessionApi.NoData));
        }

        var alerts = MarksOf(admin, files, data, owners).Alerts(records.Read(admin));
        return TypedResults.Ok(new AlertsResponse([.. alerts.Select(AlertResponse.Of)], alerts.Length));
    }
}
