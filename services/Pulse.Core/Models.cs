namespace Pulse.Core;

public class TelemetryEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EventId { get; set; } = "";          // client idempotency key (unique)
    public string Service { get; set; } = "";
    public string Level { get; set; } = "info";        // info | warn | error
    public string Message { get; set; } = "";
    public double? LatencyMs { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public string Status { get; set; } = "pending";    // pending | processed
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Incident
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Service { get; set; } = "";
    public string Type { get; set; } = "";             // error_rate | latency_spike
    public string Severity { get; set; } = "warning";
    public string Summary { get; set; } = "";
    public string Status { get; set; } = "open";       // open | resolved
    public DateTimeOffset DetectedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? Report { get; set; }                // JSON from agent runtime
    public DateTimeOffset? InvestigatedAt { get; set; }
}
