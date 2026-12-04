using Microsoft.EntityFrameworkCore;
using Pulse.Core;

namespace Pulse.Worker;

/// <summary>
/// Durable queue consumer: claims pending events with FOR UPDATE SKIP LOCKED, runs detection,
/// and marks them processed in ONE transaction. Crash => rollback => events stay pending
/// (at-least-once). Multiple workers can run safely without double-claiming a row.
/// </summary>
public class EventProcessor(IServiceScopeFactory scopes, ILogger<EventProcessor> log) : BackgroundService
{
    private const string ClaimSql =
        "SELECT * FROM events WHERE status = 'pending' ORDER BY created_at LIMIT 100 FOR UPDATE SKIP LOCKED";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        log.LogInformation("Event processor started");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var n = await ProcessBatchAsync(ct);
                if (n == 0) await Task.Delay(1000, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                log.LogError(ex, "Batch failed; retrying in 3s");
                await Task.Delay(3000, ct);
            }
        }
    }

    private async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PulseDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var batch = await db.Events.FromSqlRaw(ClaimSql).ToListAsync(ct);
        if (batch.Count == 0) return 0;

        using var activity = PulseMetrics.Source.StartActivity("process-batch");
        activity?.SetTag("batch.size", batch.Count);

        foreach (var e in batch) e.Status = "processed";
        await db.SaveChangesAsync(ct);

        foreach (var service in batch.Select(e => e.Service).Distinct())
            await DetectAsync(db, service, ct);

        await tx.CommitAsync(ct);
        PulseMetrics.Processed.Add(batch.Count);
        return batch.Count;
    }

    private async Task DetectAsync(PulseDbContext db, string service, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var split = now.AddSeconds(-60);
        var recent = await WindowAsync(db, service, split, now.AddMinutes(1), ct);
        var baseline = await WindowAsync(db, service, now.AddMinutes(-11), split, ct);

        var results = new[]
        {
            DetectionRules.ErrorRate(service, recent.Total, recent.Errors),
            DetectionRules.LatencySpike(service, recent.Avg, recent.Total, baseline.Avg, baseline.Total)
        };

        foreach (var r in results)
        {
            if (r is null) continue;
            var alreadyOpen = await db.Incidents.AnyAsync(
                i => i.Service == service && i.Type == r.Type && i.Status == "open", ct);
            if (alreadyOpen) continue;

            db.Incidents.Add(new Incident
            {
                Service = service, Type = r.Type, Severity = r.Severity, Summary = r.Summary
            });
            await db.SaveChangesAsync(ct);
            PulseMetrics.IncidentsCreated.Add(1, new KeyValuePair<string, object?>("type", r.Type));
            log.LogWarning("Incident opened: {Summary}", r.Summary);
        }
    }

    private record Agg(int Total, int Errors, double? Avg);

    private static async Task<Agg> WindowAsync(PulseDbContext db, string service,
        DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var r = await db.Events
            .Where(e => e.Service == service && e.Timestamp >= from && e.Timestamp < to)
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Count(), Errors = g.Count(e => e.Level == "error"), Avg = g.Average(e => e.LatencyMs) })
            .FirstOrDefaultAsync(ct);
        return r is null ? new Agg(0, 0, null) : new Agg(r.Total, r.Errors, r.Avg);
    }
}
