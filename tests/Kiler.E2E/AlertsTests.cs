using Kiler.DemoData;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Kiler.E2E;

/// <summary>
/// The alerts of the seal (M4.15, M4.19a, M4.20) on the demo data, whose visitor wrote the editor right into their own user
/// file: an admin sees it on the Alerts screen, and then a <c>settings.json</c> written without the seal while Kiler runs,
/// whose sealed version the admin puts back; the visitor signs in as a reader, with the banner that says why. The demo runs
/// with <c>--account</c>, which gives no marks by the owner (M4.17), so the alerts are those of the seal.
/// </summary>
[Trait("Category", "E2E")]
public class AlertsTests(KilerBrowser browser)
{
    private const string UserFileNotSealed = "Not sealed by an admin: the rights in it do not count, and the user can only read. A new temporary password seals it.";

    /// <summary>The longest wait for a write of another Kiler: the next load comes 10 s after the last one ended (M2.8).</summary>
    private static readonly LocatorAssertionsToHaveCountOptions NextLoad = new() { Timeout = 30_000 };

    [Fact(Skip = KilerBrowser.NoExe, SkipUnless = nameof(KilerBrowser.HasExe), SkipType = typeof(KilerBrowser))]
    public async Task TheAdmin_SeesTheUserFileThatIsNotSealed_AndPutsBackTheSealedSettings()
    {
        var admin = DemoKiler.Admin;
        var visitor = DemoKiler.Visitor;
        using var exe = Demo.NewExe();
        using var run = Demo.Start(exe, admin);
        await using var page = await Demo.OpenSignedInAsync(browser, run, admin);
        var p = page.Page;

        // The demo has one alert, the user file of the visitor, with no put back, as no admin sealed what it says now.
        await Banner(p, "Alerts (1)").ClickAsync();
        await Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Alerts", Level = 1 })).ToBeVisibleAsync();
        var rows = Rows(p);
        await Expect(rows).ToHaveCountAsync(1);
        var user = rows.Filter(new() { HasText = $"User {visitor.DisplayName} ({visitor.Account})" });
        await Expect(user).ToContainTextAsync(UserFileNotSealed);
        await Expect(user.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);

        // settings.json written without the seal: Kiler keeps the sealed version of its copy, and offers to put it back.
        Demo.WriteSettingsWithoutTheSeal(exe);
        await Expect(rows).ToHaveCountAsync(2, NextLoad);
        await Expect(Banner(p, "Alerts (2)")).ToBeVisibleAsync();
        var settings = rows.Filter(new() { HasText = "settings.json" });
        await Expect(settings).ToContainTextAsync("Not sealed by an admin: someone changed it outside Kiler.");
        await Expect(settings).ToContainTextAsync("Kiler takes version 1, which an admin sealed, from its local copy");
        await settings.GetByRole(AriaRole.Button, new() { Name = "Put back the sealed version" }).ClickAsync();

        // The put back seals version 1 again as version 3, after the 2 of the write, and the alert goes.
        await Expect(p.GetByText("settings.json is put back: the shared folder has its sealed version again, as version 3.")).ToBeVisibleAsync();
        await Expect(rows).ToHaveCountAsync(1);
        await Expect(Banner(p, "Alerts (1)")).ToBeVisibleAsync();

        // The link of the user file goes to the users, whose row of the visitor has the same mark.
        await user.GetByRole(AriaRole.Link, new() { Name = "Users" }).ClickAsync();
        await Expect(p.GetByRole(AriaRole.Heading, new() { Name = "Users", Level = 1 })).ToBeVisibleAsync();
        await Expect(Rows(p).Filter(new() { HasText = visitor.Account })).ToContainTextAsync(UserFileNotSealed);

        await page.CloseAsync();
    }

    [Fact(Skip = KilerBrowser.NoExe, SkipUnless = nameof(KilerBrowser.HasExe), SkipType = typeof(KilerBrowser))]
    public async Task TheVisitor_WhoWroteTheEditorRight_SignsInAsAReader_WithTheBannerThatSaysWhy()
    {
        var visitor = DemoKiler.Visitor;
        using var exe = Demo.NewExe();
        using var run = Demo.Start(exe, visitor);
        await using var page = await Demo.OpenSignedInAsync(browser, run, visitor);
        var p = page.Page;

        await Expect(p.GetByRole(AriaRole.Status).Filter(new() { HasText = "Your user file was changed outside Kiler, so the rights in it do not count and you can only read." })).ToBeVisibleAsync();
        await Expect(Demo.RecordLink(p, "Welcome to the team")).ToBeVisibleAsync();
        await Expect(Demo.Tree(p).GetByRole(AriaRole.Link, new() { Name = "New record", Exact = true })).ToHaveCountAsync(0);
        await Expect(Banner(p, "Users")).ToHaveCountAsync(0);

        await page.CloseAsync();
    }

    /// <summary>A link of the header, by its whole name.</summary>
    private static ILocator Banner(IPage p, string name) =>
        p.GetByRole(AriaRole.Banner).GetByRole(AriaRole.Link, new() { Name = name, Exact = true });

    /// <summary>The rows of the table of the screen, without its head.</summary>
    private static ILocator Rows(IPage p) => p.GetByRole(AriaRole.Main).Locator("tbody").GetByRole(AriaRole.Row);
}
