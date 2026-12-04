using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Pulse.Core;

public class PulseDbContext(DbContextOptions<PulseDbContext> options) : DbContext(options)
{
    public DbSet<TelemetryEvent> Events => Set<TelemetryEvent>();
    public DbSet<Incident> Incidents => Set<Incident>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<TelemetryEvent>().HasIndex(e => e.EventId).IsUnique();
        b.Entity<TelemetryEvent>().HasIndex(e => new { e.Status, e.CreatedAt });
        b.Entity<TelemetryEvent>().HasIndex(e => new { e.Service, e.Timestamp });
        b.Entity<Incident>().HasIndex(i => new { i.Service, i.Type, i.Status });

        // snake_case tables/columns so the Python agents can query them naturally
        foreach (var e in b.Model.GetEntityTypes())
        {
            e.SetTableName(Snake(e.GetTableName()!));
            foreach (var p in e.GetProperties()) p.SetColumnName(Snake(p.Name));
        }
    }

    private static string Snake(string s) =>
        Regex.Replace(s, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant();
}
