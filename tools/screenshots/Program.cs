// Captures admin console screenshots for docs/images using the locally installed Microsoft Edge.
// Usage: dotnet run --project tools/screenshots -- <adminBaseUrl> <email> <password> <outputDir> [--gif-frames]
// With --gif-frames it walks one editing flow in English and writes numbered frames plus frames.json
// (frame file + how long to show it) for make_gif.py instead of the docs screenshots.
// Credentials are passed in by the caller (e.g. from user-secrets); nothing is stored here.
using System.Text.Json;
using Microsoft.Playwright;

if (args.Length is not (4 or 5) || (args.Length == 5 && args[4] != "--gif-frames"))
{
    Console.Error.WriteLine("usage: <adminBaseUrl> <email> <password> <outputDir> [--gif-frames]");
    return 2;
}

var (baseUrl, email, password, output) = (args[0].TrimEnd('/'), args[1], args[2], args[3]);
var gifMode = args.Length == 5;
Directory.CreateDirectory(output);

using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge", Headless = true });
var context = await browser.NewContextAsync(new BrowserNewContextOptions
{
    ViewportSize = gifMode ? new ViewportSize { Width = 1280, Height = 720 } : new ViewportSize { Width = 1366, Height = 820 },
    Locale = gifMode ? "en-US" : "th-TH",
});
var page = await context.NewPageAsync();

// Console errors (e.g. Content-Security-Policy violations) are reported; a non-zero exit code flags them.
var consoleErrors = new List<string>();
page.Console += (_, message) =>
{
    if (message.Type == "error")
    {
        consoleErrors.Add(message.Text);
    }
};
page.PageError += (_, error) => consoleErrors.Add(error);

var frames = new List<object>();

async Task FrameAsync(int showMs)
{
    var file = $"frame-{frames.Count:D3}.png";
    await page.WaitForTimeoutAsync(250); // let the circuit finish rendering
    await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(output, file) });
    frames.Add(new { file, ms = showMs });
}

if (gifMode)
{
    // English UI for the README; the culture cookie is set before signing in.
    await page.GotoAsync($"{baseUrl}/culture/en?returnUrl=/account/login");
}
else
{
    await page.GotoAsync($"{baseUrl}/account/login");
    await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(output, "admin-login.png") });
}

await page.FillAsync("input[autocomplete=username]", email);
await page.FillAsync("input[autocomplete=current-password]", password);
if (gifMode)
{
    await FrameAsync(1400);
}

await page.ClickAsync("button[type=submit]");
await page.WaitForSelectorAsync("nav.sidebar");

if (gifMode)
{
    try
    {
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await FrameAsync(1800); // dashboard

        await page.ClickAsync("nav.sidebar a[href='configuration']");
        await page.WaitForSelectorAsync("[data-testid=empty-state]");
        await FrameAsync(1200);
        await page.ClickAsync("button.item >> nth=0");
        await page.WaitForSelectorAsync("[data-testid=detail]");
        await FrameAsync(1300);

        var merchant = page.Locator("[data-testid^=merchant-]").First;
        var original = await merchant.InputValueAsync();
        await merchant.FillAsync(original + "-2");
        await page.WaitForSelectorAsync("[data-testid=badge-unsaved]");
        await FrameAsync(1800); // unsaved badge in the list
        await page.ClickAsync("[data-testid=save]");
        await page.WaitForSelectorAsync("[data-testid=saved]");
        await FrameAsync(1600);

        // Put the merchant id back so the demo tenant keeps working with the mock provider.
        await merchant.FillAsync(original);
        await page.WaitForSelectorAsync("[data-testid=badge-unsaved]");
        await page.ClickAsync("[data-testid=save]");
        // Saved and clean again; otherwise NavigationLock would ask before leaving the page.
        await page.WaitForSelectorAsync("[data-testid=badge-unsaved]", new PageWaitForSelectorOptions { State = WaitForSelectorState.Detached });
        await page.WaitForSelectorAsync("[data-testid=save]:disabled");

        await page.ClickAsync("nav.sidebar a[href='payments']");
        await page.WaitForSelectorAsync("table");
        await FrameAsync(1600);
        await page.ClickAsync("table button >> nth=0");
        await page.WaitForSelectorAsync("section.card");
        await FrameAsync(2600); // callback log of the newest payment

        await page.ClickAsync("nav.sidebar a[href='audit']");
        await page.WaitForSelectorAsync("table");
        await FrameAsync(2400); // the edits above, secrets masked
    }
    finally
    {
        foreach (var error in consoleErrors)
        {
            Console.Error.WriteLine("console error: " + error);
        }
    }

    await File.WriteAllTextAsync(Path.Combine(output, "frames.json"), JsonSerializer.Serialize(frames));
    Console.WriteLine($"captured {frames.Count} frames");
    return consoleErrors.Count == 0 ? 0 : 3;
}

async Task ShotAsync(string path, string file, Func<Task>? prepare = null)
{
    await page.GotoAsync(baseUrl + path);
    await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
    await page.WaitForSelectorAsync("h1");
    if (prepare is not null)
    {
        await prepare();
    }

    await page.WaitForTimeoutAsync(400);
    await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(output, file), FullPage = false });
    Console.WriteLine($"captured {file}");
}

try
{
    await ShotAsync("/", "admin-dashboard.png");
    await ShotAsync("/configuration", "admin-config-editor.png", async () =>
    {
        await page.ClickAsync("button.item >> nth=0");
        await page.WaitForSelectorAsync("[data-testid=detail]");
        var merchant = page.Locator("[data-testid^=merchant-]").First;
        await merchant.FillAsync(await merchant.InputValueAsync() + "-EDIT");
        await page.WaitForSelectorAsync("[data-testid=badge-unsaved]");
    });
    await ShotAsync("/payments", "admin-payments.png", async () =>
    {
        await page.ClickAsync("table button >> nth=0");
        await page.WaitForSelectorAsync("section.card");
    });
    await ShotAsync("/tenants", "admin-tenants.png");

    // AI support chat (needs AiSupportChat running and configured; otherwise both say "not available").
    await ShotAsync("/bot-settings", "admin-bot-settings.png", async () =>
    {
        if (await page.Locator("[data-testid=bot-not-configured]").CountAsync() > 0)
        {
            return;
        }

        await page.ClickAsync("button.item >> nth=0");
        await page.WaitForSelectorAsync("[data-testid=bot-detail]");
        if (await page.Locator("[data-testid=bot-enable]").CountAsync() > 0)
        {
            await page.ClickAsync("[data-testid=bot-enable]");
            await page.WaitForSelectorAsync("[data-testid=bot-form], [data-testid=bot-message]");
        }
    });
    await ShotAsync("/", "admin-chat.png", async () =>
    {
        await page.ClickAsync("[data-testid=chat-open]");
        await page.WaitForSelectorAsync("[data-testid=chat-window]");
        var tenants = page.Locator("[data-testid=chat-tenant] option");
        await page.WaitForSelectorAsync("[data-testid=chat-tenant], [data-testid=chat-unavailable], [data-testid=chat-no-tenants]");
        if (await tenants.CountAsync() > 1)
        {
            await page.SelectOptionAsync("[data-testid=chat-tenant]", new SelectOptionValue { Index = 1 });
            await page.WaitForSelectorAsync("[data-testid=chat-draft]");
        }
    });
}
finally
{
    foreach (var error in consoleErrors)
    {
        Console.Error.WriteLine("console error: " + error);
    }
}

return consoleErrors.Count == 0 ? 0 : 3;
