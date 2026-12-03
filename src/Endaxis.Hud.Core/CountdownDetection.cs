namespace Endaxis.Hud.Core;

public enum CountdownDetectionPhase
{
    Checking,
    WaitingForClear,
    Watching,
    Confirming,
    Triggered,
}

public sealed class CountdownDetection
{
    private const double MatchThreshold = 0.88;
    private long firstMatchAt;

    public CountdownDetectionPhase Phase { get; private set; } = CountdownDetectionPhase.Checking;

    // Samples are fed in order. A confirmed match yields its first sample timestamp once.
    public long? Observe(double score, long timestamp)
    {
        var matched = double.IsFinite(score) && score >= MatchThreshold;
        switch (Phase)
        {
            case CountdownDetectionPhase.Checking:
                Phase = matched ? CountdownDetectionPhase.WaitingForClear : CountdownDetectionPhase.Watching;
                break;
            case CountdownDetectionPhase.WaitingForClear when !matched:
            case CountdownDetectionPhase.Confirming when !matched:
                Phase = CountdownDetectionPhase.Watching;
                break;
            case CountdownDetectionPhase.Watching when matched:
                firstMatchAt = timestamp;
                Phase = CountdownDetectionPhase.Confirming;
                break;
            case CountdownDetectionPhase.Confirming:
                Phase = CountdownDetectionPhase.Triggered;
                return firstMatchAt;
        }
        return null;
    }
}
