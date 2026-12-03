using Avalonia;
using Xunit;

namespace Endaxis.Hud.Desktop.Tests;

public sealed class CountdownCaptureTests
{
    [Fact]
    public void ReverseDragClampsToViewportAndMapsToPhysicalPixels()
    {
        var selected = CountdownRegionPicker.RegionFromDrag(new Point(700, 90), new Point(500.5, -10),
            new Size(640, 360), new PixelSize(960, 540));

        Assert.Equal(new PixelRect(750, 0, 210, 135), selected);
    }

    [Fact]
    public void FrozenCropAndLiveRegionProduceTheSamePattern()
    {
        byte[] desktop = new byte[80 * 42 * 4];
        byte[] liveCrop = new byte[64 * 32 * 4];
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                var pixel = ((y + 5) * 80 + x + 9) * 4;
                desktop[pixel] = (byte)(2 * x);
                desktop[pixel + 1] = (byte)(4 * y);
                desktop[pixel + 2] = 90;
                desktop.AsSpan(pixel, 3).CopyTo(liveCrop.AsSpan((y * 64 + x) * 4, 3));
                liveCrop[(y * 64 + x) * 4 + 3] = 255;
            }
        }

        Assert.Equal(liveCrop, WindowsCountdownCapture.ResizePattern(desktop, new PixelSize(80, 42),
            new PixelRect(9, 5, 64, 32)));
        Assert.Equal(liveCrop, WindowsCountdownCapture.ResizePattern(liveCrop, new PixelSize(64, 32),
            new PixelRect(0, 0, 64, 32)));
    }
}
