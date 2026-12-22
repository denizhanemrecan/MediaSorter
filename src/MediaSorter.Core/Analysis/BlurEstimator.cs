namespace MediaSorter.Core.Analysis;

public static class BlurEstimator
{
    public const int Side = 1024;

    private const int PixelCount = Side * Side;
    private const int TileSide = 64;
    private const int TilesPerSide = Side / TileSide;
    private const int AveragingRadius = 4;
    private const double MinTexturedTileDeviation = 10;
    private const int MinTexturedTiles = 6;
    private const int SharpestTilesJudged = 6;

    public static double? Estimate(ReadOnlySpan<byte> gray)
    {
        if (gray.Length != PixelCount)
            throw new ArgumentException($"Expected {Side}x{Side} pixels.", nameof(gray));

        var scores = new List<double>(TilesPerSide * TilesPerSide);
        for (int y = 0; y < Side; y += TileSide)
            for (int x = 0; x < Side; x += TileSide)
                if (EstimateTile(gray, x, y) is { } score)
                    scores.Add(score);
        if (scores.Count < MinTexturedTiles)
            return null;
        scores.Sort();
        return scores.Take(SharpestTilesJudged).Average();
    }

    private static double? EstimateTile(ReadOnlySpan<byte> gray, int left, int top)
    {
        double sum = 0, squares = 0;
        for (int y = top; y < top + TileSide; y++)
            foreach (var v in gray.Slice(y * Side + left, TileSide))
            {
                sum += v;
                squares += v * v;
            }
        const int pixels = TileSide * TileSide;
        if (Math.Sqrt(Math.Max(0, squares / pixels - sum / pixels * (sum / pixels))) < MinTexturedTileDeviation)
            return null;
        return Math.Max(GradientKeptAfterBlurring(gray, top * Side + left, 1, Side), GradientKeptAfterBlurring(gray, top * Side + left, Side, 1));
    }

    private static double GradientKeptAfterBlurring(ReadOnlySpan<byte> gray, int origin, int step, int lineStep)
    {
        const int window = 2 * AveragingRadius + 1;
        long total = 0, lost = 0;
        for (int line = 0; line < TileSide; line++)
        {
            int start = origin + line * lineStep;
            for (int i = AveragingRadius + 1; i < TileSide - AveragingRadius; i++)
            {
                int at = start + i * step;
                int difference = Math.Abs(gray[at] - gray[at - step]) * window;
                int averaged = Math.Abs(gray[at + AveragingRadius * step] - gray[at - (AveragingRadius + 1) * step]);
                total += difference;
                lost += Math.Max(0, difference - averaged);
            }
        }
        return total == 0 ? 1 : 1 - (double)lost / total;
    }
}
