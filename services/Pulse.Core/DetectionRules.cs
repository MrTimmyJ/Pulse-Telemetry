namespace Pulse.Core;

public record DetectionResult(string Type, string Severity, string Summary);

/// <summary>Pure, deterministic detection rules. No AI, no I/O, easy to unit test.</summary>
public static class DetectionRules
{
    public static DetectionResult? ErrorRate(string service, int total, int errors,
        int minEvents = 10, double threshold = 0.3)
    {
        if (total < minEvents) return null;
        var ratio = (double)errors / total;
        if (ratio < threshold) return null;
        var sev = ratio >= 0.6 ? "critical" : "warning";
        return new("error_rate", sev,
            $"{service}: error rate {ratio:P0} ({errors}/{total}) in the last 60s");
    }

    public static DetectionResult? LatencySpike(string service, double? recentAvg, int recentCount,
        double? baselineAvg, int baselineCount, double factor = 3.0, double minMs = 300,
        int minRecent = 10, int minBaseline = 20)
    {
        if (recentAvg is null || baselineAvg is null) return null;
        if (recentCount < minRecent || baselineCount < minBaseline) return null;
        if (recentAvg < minMs || recentAvg < baselineAvg * factor) return null;
        return new("latency_spike", "warning",
            $"{service}: avg latency {recentAvg:F0}ms vs baseline {baselineAvg:F0}ms ({recentAvg / baselineAvg:F1}x)");
    }
}
