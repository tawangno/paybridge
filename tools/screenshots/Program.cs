// Captures admin console screenshots for docs/images using the locally installed Microsoft Edge.
// Usage: dotnet run --project tools/screenshots -- <adminBaseUrl> <email> <password> <outputDir>
// Credentials are passed in by the caller (e.g. from user-secrets); nothing is stored here.
using Microsoft.Playwright;

if (args.Length != 4)
{
    Console.Error.WriteLine("usage: <adminBaseUrl> <email> <password> <outputDir>");
    return 2;
}

var (baseUrl, email, password, output) = (args[0].TrimEnd('/'), args[1], args[2], args[3]);
Directory.CreateDirectory(output);

using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = "msedge", Headless = true });
var context = await browser.NewContextAsync(new BrowserNewContextOptions
{
    ViewportSize = new ViewportSize { Width = 1366, Height = 820 },
    Locale = "th-TH",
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

await page.GotoAsync($"{baseUrl}/account/login");
await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(output, "admin-login.png") });
await page.FillAsync("input[autocomplete=username]", email);
await page.FillAsync("input[autocomplete=current-password]", password);
await page.ClickAsync("button[type=submit]");
await page.WaitForSelectorAsync("nav.sidebar");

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
}
finally
{
    foreach (var error in consoleErrors)
    {
        Console.Error.WriteLine("console error: " + error);
    }
}

return consoleErrors.Count == 0 ? 0 : 3;
