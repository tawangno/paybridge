var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", () => "PayBridge API");

app.Run();

/// <summary>Exposes the entry point type to <c>WebApplicationFactory</c> in integration tests.</summary>
public partial class Program;
