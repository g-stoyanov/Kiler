using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Kiler.Core;

namespace Kiler.App.Tests;

/// <summary>
/// <c>GET /api/admin/alerts</c> and the marks of <c>GET /api/admin/users</c> (M4.18a, docs/api.md) on a made-up Kiler
/// (<see cref="MadeUpKiler"/>), whose <c>levels.json</c> someone damaged after the local copy saw it sealed. Every file that a
/// test writes has the owner of the account that runs it, so the accounts of the owners are a fake that makes that owner one
/// account, or none (<c>--account</c>). Who the endpoint refuses is in <see cref="AdminApiTests"/>.
/// </summary>
public sealed class AlertsApiTests : IDisposable
{
    /// <summary>The longest wait for a load of a few files on the local disk, on a busy CI machine.</summary>
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(30);

    private readonly TempFolder _folder = new();
    private readonly LineWriter _output = new();
    private readonly LineWriter _errors = new();
    private KilerData? _data;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string DataFolder => Path.Combine(_folder.Path, "data");

    public void Dispose()
    {
        _data?.Dispose();
        _output.Dispose();
        _errors.Dispose();
        _folder.Dispose();
    }

    /// <summary>
    /// The files that an admin wrote, or whose owners are not known, have only the marks by the seal and their change outside
    /// Kiler: the damaged <c>levels.json</c>, with the sealed version that Kiler takes from the copy, and the two user files
    /// that their users wrote themselves. Owned by a user who is not an admin, every file but that user's own is marked for it.
    /// </summary>
    [Theory]
    [InlineData(MadeUpKiler.Admin, true)]
    [InlineData(null, false)]
    [InlineData(MadeUpKiler.User, true)]
    public async Task TheAlerts_GiveEachMarkedFile_WithItsMarks_AndTheUsersListGivesTheMarksOfEach(string? owner, bool known)
    {
        var owners = new Owners(owner, known);
        await using var server = await StartWithLevelsDamagedAsync(owners);
        using var client = await SignedInAsync(server);

        var alerts = await GetAsync(client, "/api/admin/alerts");
        var users = await GetAsync(client, "/api/admin/users");

        var byOther = owner == MadeUpKiler.User;
        var mark = byOther ? ",ownerNotAllowed" : "";
        string[] expected = byOther
            ?
            [
                "levels|-|invalid,ownerNotAllowed,changedOutside",
                "settings|-|ownerNotAllowed",
                "user|demo.admin|ownerNotAllowed",
                "user|demo.editor|ownerNotAllowed",
                "user|demo.raised|notSealed,ownerNotAllowed",
                "user|demo.stranger|notSealed,ownerNotAllowed",
                "user|demo.temp|ownerNotAllowed",
            ]
            : ["levels|-|invalid,changedOutside", "user|demo.raised|notSealed", "user|demo.stranger|notSealed"];
        Assert.Equal(expected, alerts["alerts"]!.AsArray().Select(alert => $"{(string?)alert!["file"]}|{(string?)alert["id"] ?? "-"}|{Reasons(alert["marks"]!)}"));
        Assert.Equal(expected.Length, (int?)alerts["count"]);
        var levels = alerts["alerts"]![0]!;
        var ownerMark = byOther ? new JsonArray(Mark("ownerNotAllowed", owner: MadeUpKiler.User)) : [];
        Assert.True(
            JsonNode.DeepEquals(
                new JsonObject
                {
                    ["file"] = "levels",
                    ["id"] = null,
                    ["inTrash"] = false,
                    ["name"] = null,
                    ["sealed"] = new JsonObject { ["version"] = 1, ["onShare"] = false },
                    ["marks"] = new JsonArray([Mark("invalid", invalid: "The file is not valid JSON."), .. ownerMark.Select(node => node!.DeepClone()), Mark("changedOutside", outside: "damaged", lastGood: 1)]),
                },
                levels),
            $"The alert of levels.json is {levels.ToJsonString()}.");

        var listed = users["users"]!.AsArray().ToDictionary(user => (string)user!["account"]!, user => user!.AsObject());
        Assert.Equal($"notSealed{mark}", Reasons(listed[MadeUpKiler.Raised]["marks"]!));
        Assert.Equal(byOther ? "ownerNotAllowed" : "", Reasons(listed[MadeUpKiler.Admin]["marks"]!));
        Assert.Equal("", Reasons(listed[MadeUpKiler.User]["marks"]!));
        var raised = alerts["alerts"]!.AsArray().Single(alert => (string?)alert!["id"] == MadeUpKiler.Raised)!;
        Assert.Equal((string?)listed[MadeUpKiler.Raised]["displayName"], (string?)raised["name"]);
        Assert.Null(raised["sealed"]);
    }

    /// <summary>
    /// The answer of an admin action gives the user file with its marks as the team has it then: a file that this Kiler has
    /// just written has none by its owner until the next load reads the owner back, and is sealed.
    /// </summary>
    [Fact]
    public async Task AnAdminAction_AnswersWithTheMarksOfTheUserFile_WhichThisKilerHasJustWritten()
    {
        await using var server = await StartWithLevelsDamagedAsync(new Owners(MadeUpKiler.User, known: true));
        using var client = await SignedInAsync(server);

        using var response = await SendAsync(client, HttpMethod.Put, $"/api/admin/users/{MadeUpKiler.Raised}/level", new JsonObject { ["level"] = 1 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var user = (await ReadAsync(response))["user"]!;
        Assert.Equal((true, ""), ((bool?)user["sealed"], Reasons(user["marks"]!)));
    }

    private static string Reasons(JsonNode marks) => string.Join(",", marks.AsArray().Select(mark => (string?)mark!["reason"]));

    private static JsonObject Mark(string reason, string? owner = null, string? outside = null, int? lastGood = null, string? invalid = null) =>
        new() { ["reason"] = reason, ["owner"] = owner, ["outside"] = outside, ["lastGood"] = lastGood, ["invalid"] = invalid };

    private static async Task<HttpClient> SignedInAsync(KilerServer server)
    {
        var client = server.CreateSignedInClient();
        using var signedIn = await SendAsync(client, HttpMethod.Post, "/api/session", new JsonObject { ["password"] = MadeUpKiler.Password });
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        return client;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, JsonObject? body)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, Cancel);
    }

    private static async Task<JsonObject> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadAsync(response);
    }

    private static async Task<JsonObject> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        return Assert.IsType<JsonObject>(JsonNode.Parse(await response.Content.ReadAsStringAsync(Cancel)));
    }

    /// <summary>
    /// The made-up Kiler, whose local copy a first start lets see the sealed <c>levels.json</c>, which someone then damages on
    /// the share; then Kiler started again on it as the admin, with <paramref name="owners"/>, once the copy is open, so its
    /// first load has reported the damage. Its data is disposed with the test, after the server.
    /// </summary>
    private async Task<KilerServer> StartWithLevelsDamagedAsync(IOwnerAccounts owners)
    {
        MadeUpKiler.WriteTo(MadeUpData.Create(DataFolder, Path.Combine(_folder.Path, "writer")), guestMode: false);
        using (var first = OpenData())
        {
            await using var started = await StartAsync(first, owners);
        }

        await File.WriteAllTextAsync(Path.Combine(DataFolder, "levels.json"), "{", Cancel);
        _data = OpenData();
        return await StartAsync(_data, owners);
    }

    /// <summary>The data folder of the test with the local folder of its Kiler.</summary>
    private KilerData OpenData() =>
        new(DataPlace.For(DataFolder, Path.Combine(_folder.Path, "Kiler")), FileOwner.Instance, TimeProvider.System, _output, _errors);

    private static async Task<KilerServer> StartAsync(KilerData data, IOwnerAccounts owners)
    {
        var app = KilerHost.Build(new StartOptions { DataFolder = data.Folder }, data: data, account: new FakeAccount(MadeUpKiler.Admin), owners: owners);
        var server = await KilerServer.StartAsync(app, data.Folder);
        for (var waited = Stopwatch.StartNew(); data.State != DataState.Open; await Task.Delay(TimeSpan.FromMilliseconds(20), Cancel))
        {
            Assert.True(waited.Elapsed < Quick, $"The state stayed {data.State}, not open.");
        }

        return server;
    }

    /// <summary>The accounts of the owners: every owner is <paramref name="account"/>, as every file of a test has the owner that runs it; none while not <paramref name="known"/>.</summary>
    private sealed class Owners(string? account, bool known) : IOwnerAccounts
    {
        public bool Known => known;

        public string? AccountOf(string? owner) => known && owner is not null ? account : null;
    }
}
