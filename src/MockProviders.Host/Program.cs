using MockProviders.Host;
using MockProviders.Host.MockPayA;
using MockProviders.Host.MockPayB;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMockProviders(builder.Configuration);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.MapMockPayA();
app.MapMockPayB();

if (app.Environment.IsDevelopment())
{
    app.MapMockPayADevTools();
    app.MapMockPayBDevTools();
}

app.Run();
