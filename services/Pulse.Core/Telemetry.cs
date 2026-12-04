using System.Diagnostics;
using System.Diagnostics.Metrics;
using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Pulse.Core;

public static class PulseMetrics
{
    public const string Name = "Pulse";
    private static readonly Meter Meter = new(Name);
    public static readonly ActivitySource Source = new(Name);
    public static readonly Counter<long> Ingested = Meter.CreateCounter<long>("pulse.events.ingested");
    public static readonly Counter<long> Processed = Meter.CreateCounter<long>("pulse.events.processed");
    public static readonly Counter<long> IncidentsCreated = Meter.CreateCounter<long>("pulse.incidents.created");
}

public static class TelemetryExtensions
{
    /// OpenTelemetry everywhere; exports to Azure Monitor / Application Insights when
    /// APPLICATIONINSIGHTS_CONNECTION_STRING is set. Works from laptop, droplet, or Azure.
    public static IServiceCollection AddPulseTelemetry(this IServiceCollection services,
        IConfiguration config, string serviceName)
    {
        var ot = services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddSource(PulseMetrics.Name))
            .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddMeter(PulseMetrics.Name));

        var cs = config["APPLICATIONINSIGHTS_CONNECTION_STRING"];
        if (!string.IsNullOrWhiteSpace(cs))
            ot.UseAzureMonitorExporter(o => o.ConnectionString = cs);
        return services;
    }
}
