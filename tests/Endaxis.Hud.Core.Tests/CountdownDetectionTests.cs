namespace Endaxis.Hud.Core.Tests;

public sealed class CountdownDetectionTests
{
    [Theory]
    [InlineData(-1, -1)]
    [InlineData(1, 1)]
    public void ScoreToleratesSmallOffsetsAndBrightnessChanges(int offsetX, int offsetY)
    {
        var template = Assert.IsType<CountdownTemplate>(CountdownTemplate.TryCreate(MakeFrame(Pattern)));
        var brighter = MakeFrame((x, y) => (byte)Math.Round(Pattern(x - offsetX, y - offsetY) * 0.8 + 40));

        Assert.InRange(template.Score(brighter), 0.999, 1);
    }

    [Fact]
    public void ScoreRejectsMalformedOrLowInformationCaptures()
    {
        var template = Assert.IsType<CountdownTemplate>(CountdownTemplate.TryCreate(MakeFrame(Pattern)));
        var blank = MakeFrame((_, _) => 100);
        var unrelated = MakeFrame((x, y) => (x / 4 + y / 4) % 2 == 0 ? (byte)200 : (byte)40);

        Assert.Null(CountdownTemplate.TryCreate(blank));
        Assert.Null(CountdownTemplate.TryCreate(blank.AsSpan(4)));
        Assert.Equal(0, template.Score(blank));
        Assert.InRange(template.Score(unrelated), 0, 0.4);
    }

    [Fact]
    public void InitialMatchRequiresThePatternToDisappearBeforeASecondAppearanceCanTrigger()
    {
        var detector = new CountdownDetection();

        Assert.Equal(CountdownDetectionPhase.Checking, detector.Phase);
        Assert.Null(detector.Observe(0.88, 0));
        Assert.Equal(CountdownDetectionPhase.WaitingForClear, detector.Phase);
        Assert.Null(detector.Observe(1, 200));
        Assert.Equal(CountdownDetectionPhase.WaitingForClear, detector.Phase);
        Assert.Null(detector.Observe(0.879, 400));
        Assert.Equal(CountdownDetectionPhase.Watching, detector.Phase);
        Assert.Null(detector.Observe(0.88, 600));
        Assert.Equal(CountdownDetectionPhase.Confirming, detector.Phase);
        Assert.Equal(600L, detector.Observe(0.91, 800));
        Assert.Equal(CountdownDetectionPhase.Triggered, detector.Phase);
        Assert.Null(detector.Observe(1, 1000));
    }

    [Fact]
    public void AFrameBelowThresholdDiscardsAnUnconfirmedHit()
    {
        var detector = new CountdownDetection();

        Assert.Null(detector.Observe(0, 0));
        Assert.Equal(CountdownDetectionPhase.Watching, detector.Phase);
        Assert.Null(detector.Observe(0.97, 200));
        Assert.Equal(CountdownDetectionPhase.Confirming, detector.Phase);
        Assert.Null(detector.Observe(double.NaN, 400));
        Assert.Equal(CountdownDetectionPhase.Watching, detector.Phase);
        Assert.Null(detector.Observe(0.99, 600));
        Assert.Equal(600L, detector.Observe(0.9, 800));
    }

    private static byte[] MakeFrame(Func<int, int, byte> pixel)
    {
        var frame = new byte[CountdownTemplate.Width * CountdownTemplate.Height * 4];
        for (var y = 0; y < CountdownTemplate.Height; y++)
        {
            for (var x = 0; x < CountdownTemplate.Width; x++)
            {
                var index = (y * CountdownTemplate.Width + x) * 4;
                var value = pixel(x, y);
                frame[index] = (byte)(value - 10);
                frame[index + 1] = value;
                frame[index + 2] = (byte)(value + 10);
                frame[index + 3] = 255;
            }
        }
        return frame;
    }

    private static byte Pattern(int x, int y)
    {
        var left = x is >= 7 and <= 16 && y is >= 5 and <= 26 && (x <= 9 || y <= 7 || y >= 24);
        var colon = x is >= 30 and <= 32 && y is (>= 8 and <= 10) or (>= 21 and <= 23);
        var right = x is >= 46 and <= 56 && y is >= 7 and <= 24 && (x <= 48 || x >= 54 || y <= 9 || y >= 22);
        return left || colon || right ? (byte)190 : (byte)32;
    }
}
