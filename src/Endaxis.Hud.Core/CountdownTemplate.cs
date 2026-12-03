namespace Endaxis.Hud.Core;

public sealed class CountdownTemplate
{
    public const int Width = 64;
    public const int Height = 32;
    private const int Pixels = Width * Height;
    private const int Channels = 4;
    private const double MinimumContrast = 6;
    private const double MinimumEdgeEnergy = 4;

    private readonly byte[] gray;
    private readonly short[] horizontal;
    private readonly short[] vertical;

    private CountdownTemplate(byte[] gray, short[] horizontal, short[] vertical)
    {
        this.gray = gray;
        this.horizontal = horizontal;
        this.vertical = vertical;
    }

    public ReadOnlyMemory<byte> Gray => gray;

    public static CountdownTemplate? TryCreate(ReadOnlySpan<byte> bgra)
    {
        if (bgra.Length != Pixels * Channels) return null;

        var gray = new byte[Pixels];
        ReadGray(bgra, gray);
        return CreateFromOwnedPixels(gray);
    }

    public static CountdownTemplate? TryFromGray(ReadOnlySpan<byte> gray)
    {
        return gray.Length == Pixels ? CreateFromOwnedPixels(gray.ToArray()) : null;
    }

    public double Score(ReadOnlySpan<byte> bgra)
    {
        if (bgra.Length != Pixels * Channels) return 0;

        Span<byte> candidateGray = stackalloc byte[Pixels];
        Span<short> candidateHorizontal = stackalloc short[Pixels];
        Span<short> candidateVertical = stackalloc short[Pixels];
        ReadGray(bgra, candidateGray);
        if (!TryComputeEdges(candidateGray, candidateHorizontal, candidateVertical)) return 0;

        var reference = new Features(gray, horizontal, vertical);
        var candidate = new Features(candidateGray, candidateHorizontal, candidateVertical);
        var best = 0d;
        for (var offsetY = -1; offsetY <= 1; offsetY++)
        {
            for (var offsetX = -1; offsetX <= 1; offsetX++)
            {
                best = Math.Max(best, CompareAtOffset(reference, candidate, offsetX, offsetY));
            }
        }
        return best;
    }

    private static CountdownTemplate? CreateFromOwnedPixels(byte[] gray)
    {
        var horizontal = new short[Pixels];
        var vertical = new short[Pixels];
        return TryComputeEdges(gray, horizontal, vertical)
            ? new CountdownTemplate(gray, horizontal, vertical)
            : null;
    }

    private static void ReadGray(ReadOnlySpan<byte> bgra, Span<byte> gray)
    {
        for (var index = 0; index < Pixels; index++)
        {
            var offset = index * Channels;
            // Alpha is ignored. Adding one gives the nearest integer for the three-channel average.
            gray[index] = (byte)((bgra[offset] + bgra[offset + 1] + bgra[offset + 2] + 1) / 3);
        }
    }

    private static bool TryComputeEdges(ReadOnlySpan<byte> gray, Span<short> horizontal, Span<short> vertical)
    {
        var sum = 0;
        var squared = 0;
        var edgeSquared = 0;
        for (var y = 0; y < Height; y++)
        {
            var row = y * Width;
            var previousRow = Math.Max(0, y - 1) * Width;
            var nextRow = Math.Min(Height - 1, y + 1) * Width;
            for (var x = 0; x < Width; x++)
            {
                var index = row + x;
                var value = gray[index];
                sum += value;
                squared += value * value;
                var dx = gray[row + Math.Min(Width - 1, x + 1)] - gray[row + Math.Max(0, x - 1)];
                var dy = gray[nextRow + x] - gray[previousRow + x];
                horizontal[index] = (short)dx;
                vertical[index] = (short)dy;
                edgeSquared += dx * dx + dy * dy;
            }
        }

        var mean = (double)sum / Pixels;
        var variance = (double)squared / Pixels - mean * mean;
        var meanEdgeSquared = (double)edgeSquared / (2 * Pixels);
        return variance >= MinimumContrast * MinimumContrast
            && meanEdgeSquared >= MinimumEdgeEnergy * MinimumEdgeEnergy;
    }

    private static double CompareAtOffset(Features reference, Features candidate, int offsetX, int offsetY)
    {
        // Compare the shared interior so each central difference has both neighbors at this offset.
        var left = Math.Max(1, 1 - offsetX);
        var right = Math.Min(Width - 1, Width - 1 - offsetX);
        var top = Math.Max(1, 1 - offsetY);
        var bottom = Math.Min(Height - 1, Height - 1 - offsetY);
        var count = (right - left) * (bottom - top);

        var sumReference = 0;
        var sumCandidate = 0;
        var squaredReference = 0;
        var squaredCandidate = 0;
        var grayProduct = 0;
        var referenceEdgeSquared = 0;
        var candidateEdgeSquared = 0;
        var edgeProduct = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var first = y * Width + x;
                var second = (y + offsetY) * Width + x + offsetX;
                var referenceValue = reference.Gray[first];
                var candidateValue = candidate.Gray[second];
                sumReference += referenceValue;
                sumCandidate += candidateValue;
                squaredReference += referenceValue * referenceValue;
                squaredCandidate += candidateValue * candidateValue;
                grayProduct += referenceValue * candidateValue;

                var referenceDx = reference.Horizontal[first];
                var referenceDy = reference.Vertical[first];
                var candidateDx = candidate.Horizontal[second];
                var candidateDy = candidate.Vertical[second];
                referenceEdgeSquared += referenceDx * referenceDx + referenceDy * referenceDy;
                candidateEdgeSquared += candidateDx * candidateDx + candidateDy * candidateDy;
                edgeProduct += referenceDx * candidateDx + referenceDy * candidateDy;
            }
        }

        var covariance = grayProduct - (double)sumReference * sumCandidate / count;
        var referenceVariance = Math.Max(0, squaredReference - (double)sumReference * sumReference / count);
        var candidateVariance = Math.Max(0, squaredCandidate - (double)sumCandidate * sumCandidate / count);
        var grayNorm = Math.Sqrt(referenceVariance * candidateVariance);
        var edgeNorm = Math.Sqrt((double)referenceEdgeSquared * candidateEdgeSquared);
        var grayScore = CorrelationScore(covariance, grayNorm);
        var edgeScore = CorrelationScore(edgeProduct, edgeNorm);
        if (grayNorm < 1e-6) return edgeScore;
        if (edgeNorm < 1e-6) return grayScore;

        return Math.Clamp(grayScore * 0.35 + edgeScore * 0.65, 0, 1);
    }

    private static double CorrelationScore(double product, double norm)
    {
        return norm > 0 ? Math.Clamp(product / norm, 0, 1) : 0;
    }

    private readonly ref struct Features
    {
        public Features(ReadOnlySpan<byte> gray, ReadOnlySpan<short> horizontal, ReadOnlySpan<short> vertical)
        {
            Gray = gray;
            Horizontal = horizontal;
            Vertical = vertical;
        }

        public ReadOnlySpan<byte> Gray { get; }
        public ReadOnlySpan<short> Horizontal { get; }
        public ReadOnlySpan<short> Vertical { get; }
    }
}
