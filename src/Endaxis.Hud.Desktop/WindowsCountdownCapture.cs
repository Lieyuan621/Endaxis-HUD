using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;

namespace Endaxis.Hud.Desktop;

internal static partial class WindowsCountdownCapture
{
    private const int BytesPerPixel = 4;
    private const int PatternWidth = 64;
    private const int PatternHeight = 32;
    private const int MaxCapturePixels = 64 * 1024 * 1024;
    private const uint CopyVisibleLayers = 0x40CC0020; // SRCCOPY | CAPTUREBLT

    internal static byte[] FreezeDisplay(PixelRect displayBounds) =>
        Capture(displayBounds, static (pixels, _) => pixels.ToArray());

    internal static byte[] CapturePattern(PixelRect absoluteRegion) =>
        Capture(absoluteRegion, static (pixels, size) => ResizePattern(pixels, size, new PixelRect(size)));

    internal static byte[] ResizePattern(ReadOnlySpan<byte> pixels, PixelSize size, PixelRect region)
    {
        if (size.Width <= 0 || size.Height <= 0 || pixels.Length != (long)size.Width * size.Height * BytesPerPixel ||
            region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0 ||
            region.Width > size.Width - region.X || region.Height > size.Height - region.Y)
            throw new ArgumentOutOfRangeException(nameof(region));

        // Sample pixel centers within the crop so the frozen frame and live region share the same mapping.
        Span<Sample> columns = stackalloc Sample[PatternWidth];
        for (var x = 0; x < columns.Length; x++)
            columns[x] = SampleAt(x, columns.Length, region.X, region.Width);

        var pattern = new byte[PatternWidth * PatternHeight * BytesPerPixel];
        for (var y = 0; y < PatternHeight; y++)
        {
            var row = SampleAt(y, PatternHeight, region.Y, region.Height);
            for (var x = 0; x < PatternWidth; x++)
            {
                var column = columns[x];
                var topLeft = (row.Start * size.Width + column.Start) * BytesPerPixel;
                var topRight = (row.Start * size.Width + column.End) * BytesPerPixel;
                var bottomLeft = (row.End * size.Width + column.Start) * BytesPerPixel;
                var bottomRight = (row.End * size.Width + column.End) * BytesPerPixel;
                var offset = (y * PatternWidth + x) * BytesPerPixel;
                for (var channel = 0; channel < 3; channel++)
                {
                    var top = Lerp(pixels[topLeft + channel], pixels[topRight + channel], column.Fraction);
                    var bottom = Lerp(pixels[bottomLeft + channel], pixels[bottomRight + channel], column.Fraction);
                    pattern[offset + channel] = (byte)Math.Floor(Lerp(top, bottom, row.Fraction) + 0.5);
                }
                pattern[offset + 3] = 255;
            }
        }
        return pattern;
    }

    private readonly record struct Sample(int Start, int End, double Fraction);

    private static Sample SampleAt(int index, int targetSize, int sourceStart, int sourceSize)
    {
        var position = Math.Clamp((index + 0.5) * sourceSize / targetSize - 0.5, 0, sourceSize - 1);
        var start = (int)position;
        return new Sample(sourceStart + start, sourceStart + Math.Min(start + 1, sourceSize - 1), position - start);
    }

    private static double Lerp(double start, double end, double fraction) => start + (end - start) * fraction;

    private delegate byte[] ReadCapture(ReadOnlySpan<byte> pixels, PixelSize size);

    private static unsafe byte[] Capture(PixelRect region, ReadCapture read)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("屏幕倒计时识别需要 Windows。");
        var pixelCount = (long)region.Width * region.Height;
        if (region.Width <= 0 || region.Height <= 0 || pixelCount > MaxCapturePixels)
            throw new IOException("要读取的屏幕区域尺寸无效。");

        var screen = GetDC(0);
        if (screen == 0)
            throw CaptureFailed();
        nint memory = 0;
        nint bitmap = 0;
        nint original = 0;
        try
        {
            memory = CreateCompatibleDC(screen);
            if (memory == 0)
                throw CaptureFailed();

            var header = new BitmapInfoHeader
            {
                Size = (uint)sizeof(BitmapInfoHeader),
                Width = region.Width,
                Height = -region.Height, // A negative height places the first scanline at the top.
                Planes = 1,
                BitCount = 32,
            };
            bitmap = CreateDIBSection(screen, in header, 0, out var address, 0, 0);
            if (bitmap == 0 || address == 0)
                throw CaptureFailed();

            original = SelectObject(memory, bitmap);
            if (original == 0 || original == -1 ||
                BitBlt(memory, 0, 0, region.Width, region.Height, screen, region.X, region.Y, CopyVisibleLayers) == 0 ||
                GdiFlush() == 0)
                throw CaptureFailed();

            return read(new ReadOnlySpan<byte>((void*)address, (int)pixelCount * BytesPerPixel), region.Size);
        }
        finally
        {
            if (original != 0 && original != -1)
                SelectObject(memory, original);
            if (bitmap != 0)
                DeleteObject(bitmap);
            if (memory != 0)
                DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    private static IOException CaptureFailed() =>
        new("无法读取屏幕区域。", new Win32Exception(Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPixelsPerMeter;
        public int YPixelsPerMeter;
        public uint ColorsUsed;
        public uint ImportantColors;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateDIBSection(nint dc, in BitmapInfoHeader header, uint usage,
        out nint bits, nint section, uint offset);
    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint SelectObject(nint dc, nint value);
    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int BitBlt(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, uint operation);
    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int GdiFlush();
    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint value);
    [LibraryImport("gdi32.dll")]
    private static partial int DeleteDC(nint dc);
}
