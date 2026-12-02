using AIEngineTools.Application;
using AIEngineTools.Infrastructure;
using AIEngineTools.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using var instance = new Mutex(true, @"Local\AIEngineTools.Worker" + HubInstance.Suffix, out var first);
if (!first)
{
    return 0;
}

var hub = await HubFactory.CreateAsync();
var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddProvider(new FileLoggerProvider(hub.Paths.Logs));
builder.Services.AddSingleton(hub);
builder.Services.AddHostedService<WorkerService>();
await builder.Build().RunAsync();
return 0;
