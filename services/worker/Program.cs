using Microsoft.EntityFrameworkCore;
using Pulse.Core;
using Pulse.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddDbContext<PulseDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Pulse")));
builder.Services.AddPulseTelemetry(builder.Configuration, "pulse-worker");
builder.Services.AddHostedService<EventProcessor>();
await builder.Build().RunAsync();
