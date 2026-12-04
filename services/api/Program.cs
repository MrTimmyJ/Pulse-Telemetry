using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pulse.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<PulseDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Pulse")));
builder.Services.AddPulseTelemetry(builder.Configuration, "pulse-api");
builder.Services.AddHttpClient("agents", c =>
{
    c.BaseAddress = new Uri(builder.Configuration["Agents:Url"] ?? "http://localhost:8000");
    c.Timeout = TimeSpan.FromSeconds(120);
});

var app = builder.Build();

// Create schema (swap for EF migrations once the model stabilizes). Retry while Postgres starts.
for (var i = 0; i < 15; i++)
{
    try
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PulseDbContext>().Database.EnsureCreatedAsync();
        break;
    }
    catch (Exception ex) when (i < 14)
    {
        app.Logger.LogWarning("DB not ready ({Msg}); retrying", ex.Message);
        await Task.Delay(2000);
    }
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/events", (EventDto dto, PulseDbContext db) => Ingest([dto], db));
app.MapPost("/events/batch", (List<EventDto> dtos, PulseDbContext db) => Ingest(dtos, db));

app.MapGet("/events", async (PulseDbContext db, string? service, string? level, int? limit) =>
{
    var q = db.Events.AsNoTracking().AsQueryable();
    if (!string.IsNullOrWhiteSpace(service)) q = q.Where(e => e.Service == service);
    if (!string.IsNullOrWhiteSpace(level)) q = q.Where(e => e.Level == level);
    return await q.OrderByDescending(e => e.Timestamp).Take(Math.Clamp(limit ?? 50, 1, 500)).ToListAsync();
});

app.MapGet("/stats", async (PulseDbContext db) =>
{
    var since = DateTimeOffset.UtcNow.AddMinutes(-5);
    var services = await db.Events.Where(e => e.Timestamp >= since)
        .GroupBy(e => e.Service)
        .Select(g => new
        {
            service = g.Key,
            events = g.Count(),
            errors = g.Count(e => e.Level == "error"),
            avgLatencyMs = g.Average(e => e.LatencyMs)
        }).ToListAsync();
    return Results.Ok(new
    {
        totalEvents = await db.Events.CountAsync(),
        pendingEvents = await db.Events.CountAsync(e => e.Status == "pending"),
        openIncidents = await db.Incidents.CountAsync(i => i.Status == "open"),
        services
    });
});

app.MapGet("/incidents", async (PulseDbContext db) =>
    await db.Incidents.AsNoTracking().OrderByDescending(i => i.DetectedAt).Take(50).ToListAsync());

app.MapGet("/incidents/{id:guid}", async (Guid id, PulseDbContext db) =>
    await db.Incidents.FindAsync(id) is { } inc ? Results.Ok(inc) : Results.NotFound());

app.MapPost("/incidents/{id:guid}/resolve", async (Guid id, PulseDbContext db) =>
{
    var inc = await db.Incidents.FindAsync(id);
    if (inc is null) return Results.NotFound();
    inc.Status = "resolved";
    await db.SaveChangesAsync();
    return Results.Ok(inc);
});

app.MapPost("/incidents/{id:guid}/investigate", async (Guid id, PulseDbContext db, IHttpClientFactory http) =>
{
    var inc = await db.Incidents.FindAsync(id);
    if (inc is null) return Results.NotFound();
    try
    {
        var res = await http.CreateClient("agents").PostAsJsonAsync("/investigate", new { incident_id = id });
        if (!res.IsSuccessStatusCode)
            return Results.Problem($"Agent runtime returned {(int)res.StatusCode}", statusCode: 502);
        inc.Report = await res.Content.ReadAsStringAsync();
        inc.InvestigatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        return Results.Ok(inc);
    }
    catch (HttpRequestException)
    {
        return Results.Problem("Agent runtime unreachable", statusCode: 503);
    }
});

app.Run();

static async Task<IResult> Ingest(List<EventDto> dtos, PulseDbContext db)
{
    if (dtos.Count is 0 or > 1000) return Results.BadRequest(new { error = "Send 1-1000 events." });
    var errors = dtos.Select(Validate).Where(e => e is not null).ToList();
    if (errors.Count > 0) return Results.BadRequest(new { errors });

    var events = dtos.Select(d => new TelemetryEvent
    {
        EventId = d.EventId ?? Guid.NewGuid().ToString("N"),
        Service = d.Service!.Trim(),
        Level = d.Level!.ToLowerInvariant(),
        Message = d.Message ?? "",
        LatencyMs = d.LatencyMs,
        Timestamp = (d.Timestamp ?? DateTimeOffset.UtcNow).ToUniversalTime()
    }).GroupBy(e => e.EventId).Select(g => g.First()).ToList();

    var ids = events.Select(e => e.EventId).ToList();
    var existing = (await db.Events.Where(e => ids.Contains(e.EventId)).Select(e => e.EventId).ToListAsync()).ToHashSet();
    var fresh = events.Where(e => !existing.Contains(e.EventId)).ToList();

    db.Events.AddRange(fresh);
    try { await db.SaveChangesAsync(); }
    catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
    {
        return Results.Conflict(new { error = "Concurrent duplicate event id; retry." });
    }
    PulseMetrics.Ingested.Add(fresh.Count);
    return Results.Accepted(value: new { accepted = fresh.Count, duplicates = dtos.Count - fresh.Count });
}

static string? Validate(EventDto d)
{
    if (string.IsNullOrWhiteSpace(d.Service) || d.Service.Length > 100) return "service required (<=100 chars)";
    if (d.Level is null || !new[] { "info", "warn", "error" }.Contains(d.Level.ToLowerInvariant()))
        return "level must be info|warn|error";
    if (d.Message?.Length > 2000) return "message too long (<=2000)";
    if (d.LatencyMs is < 0) return "latencyMs must be >= 0";
    return null;
}

record EventDto(string? EventId, string? Service, string? Level, string? Message,
                double? LatencyMs, DateTimeOffset? Timestamp);
