using Platform.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddPlatformWorker(builder.Configuration);

var host = builder.Build();
host.Run();
