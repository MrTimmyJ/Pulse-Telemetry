using Pulse.Core;
using Xunit;

public class DetectionRulesTests
{
    [Fact]
    public void ErrorRate_Triggers_WhenRatioExceedsThreshold()
    {
        var r = DetectionRules.ErrorRate("checkout", total: 100, errors: 40);
        Assert.NotNull(r);
        Assert.Equal("error_rate", r!.Type);
        Assert.Equal("warning", r.Severity);
    }

    [Fact]
    public void ErrorRate_Critical_WhenMostEventsFail() =>
        Assert.Equal("critical", DetectionRules.ErrorRate("checkout", 100, 70)!.Severity);

    [Fact]
    public void ErrorRate_Ignores_LowVolume() =>
        Assert.Null(DetectionRules.ErrorRate("checkout", total: 5, errors: 5));

    [Fact]
    public void ErrorRate_Ignores_HealthyService() =>
        Assert.Null(DetectionRules.ErrorRate("checkout", 200, 4));

    [Fact]
    public void LatencySpike_Triggers_WhenWellAboveBaseline()
    {
        var r = DetectionRules.LatencySpike("api", 900, 50, 120, 200);
        Assert.Equal("latency_spike", r!.Type);
    }

    [Fact]
    public void LatencySpike_Null_WithoutBaseline() =>
        Assert.Null(DetectionRules.LatencySpike("api", 900, 50, null, 0));

    [Fact]
    public void LatencySpike_Null_WhenBelowAbsoluteFloor() =>
        Assert.Null(DetectionRules.LatencySpike("api", 200, 50, 20, 200));
}
