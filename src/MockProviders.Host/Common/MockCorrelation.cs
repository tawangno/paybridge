namespace MockProviders.Host.Common;

/// <summary>
/// Honours the caller's <c>X-Correlation-Id</c> like a real provider that echoes a request id: it is
/// returned on the response, added to the log scope and sent back on the callback for that transaction.
/// </summary>
public static class MockCorrelation
{
    public const string HeaderName = "X-Correlation-Id";

    private const string ItemKey = "MockCorrelationId";

    public static string? From(HttpContext context) => context?.Items[ItemKey] as string;

    public static IApplicationBuilder UseMockCorrelation(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var incoming = context.Request.Headers[HeaderName].ToString();
            var id = IsValid(incoming) ? incoming : Guid.NewGuid().ToString("N");
            context.Items[ItemKey] = id;
            context.Response.Headers[HeaderName] = id;
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("MockProviders.Correlation");
            using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
            {
                await next(context);
            }
        });

    private static bool IsValid(string id) =>
        id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
