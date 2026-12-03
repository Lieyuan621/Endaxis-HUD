using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal static class CountdownMonitor
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);

    internal static async Task<long> WaitForMatchAsync(
        Func<double> sample, Action<CountdownDetectionPhase> onPhase, TimeProvider clock, CancellationToken cancellation)
    {
        var detection = new CountdownDetection();
        while (true)
        {
            var (score, timestamp) = await Task.Run(() => (sample(), clock.GetTimestamp()), cancellation);
            cancellation.ThrowIfCancellationRequested();
            var previous = detection.Phase;
            if (detection.Observe(score, timestamp) is { } firstMatch)
                return firstMatch;
            if (previous != detection.Phase)
                onPhase(detection.Phase);
            await Task.Delay(Interval, clock, cancellation);
        }
    }
}
