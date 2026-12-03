using Endaxis.Hud.Core;
using Xunit;

namespace Endaxis.Hud.Desktop.Tests;

public sealed class CountdownMonitorTests
{
    [Fact]
    public async Task WaitsForAnExistingPatternToClearAndReturnsTheNewOccurrenceOnce()
    {
        var clock = new SampleClock();
        var pattern = CountdownReferenceStoreTests.Pattern();
        var blank = new byte[pattern.Length];
        var template = Assert.IsType<CountdownTemplate>(CountdownTemplate.TryCreate(pattern));
        var frames = new Queue<byte[]>([pattern, blank, pattern, pattern]);
        var phases = new List<CountdownDetectionPhase>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var first = await CountdownMonitor.WaitForMatchAsync(() =>
        {
            clock.Timestamp += 200;
            return template.Score(frames.Dequeue());
        }, phases.Add, clock, limit.Token);

        Assert.Equal(600, first);
        Assert.Empty(frames);
        Assert.Equal(
            [CountdownDetectionPhase.WaitingForClear, CountdownDetectionPhase.Watching, CountdownDetectionPhase.Confirming],
            phases);
    }

    [Fact]
    public async Task InFlightCaptureIsIgnoredAfterDisarm()
    {
        List<CountdownDetectionPhase> phases = [];
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CountdownMonitor.WaitForMatchAsync(
            () =>
            {
                cancellation.Cancel();
                return 1;
            }, phases.Add, TimeProvider.System, cancellation.Token));
        Assert.Empty(phases);
    }

    private sealed class SampleClock : TimeProvider
    {
        public long Timestamp { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Timestamp;
    }
}
