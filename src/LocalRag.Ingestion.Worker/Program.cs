using LocalRag.Ingestion.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddIngestion(builder.Configuration);
builder.Services.AddHostedService<IngestionBackgroundService>();

var host = builder.Build();
await host.RunAsync();
