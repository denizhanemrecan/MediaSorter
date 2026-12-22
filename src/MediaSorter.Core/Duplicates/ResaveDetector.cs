using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Duplicates;

public static class ResaveDetector
{
    private const int LargestSide = 1536;
    private const double MinStepRatio = 1.5;
    private const double RoundingNoise = 0.7;
    private const double MaxChance = 0.75;
    private const double RoundingDownShare = 0.7;
    private const double MinHitRate = 0.85;
    private const double MinAboveChance = 0.75;
    private const int MinSamples = 400;
    private const int MaxDiagonal = 5;

    private static readonly int[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63
    ];

    private static readonly double[,] Cosines = CreateCosines();

    public static bool CanCompare(JpegCompression file, JpegCompression coarser) =>
        file.Width == coarser.Width && file.Height == coarser.Height && coarser.Coarseness > file.Coarseness;

    public static async Task<bool> WasSavedFromAsync(string path, JpegCompression file, JpegCompression coarser, FfmpegTools ffmpeg, CancellationToken ct)
    {
        int width = Math.Min(file.Width, LargestSide) / 8 * 8, height = Math.Min(file.Height, LargestSide) / 8 * 8;
        if (!CanCompare(file, coarser) || width == 0 || height == 0)
            return false;
        int left = (file.Width - width) / 16 * 8, top = (file.Height - height) / 16 * 8;
        return await ffmpeg.DecodeJpegLumaAsync(path, left, top, width, height, ct).ConfigureAwait(false) is { } luma
               && HasStepsOf(luma, width, file.LumaSteps, coarser.LumaSteps);
    }

    private static bool HasStepsOf(byte[] luma, int width, IReadOnlyList<int> steps, IReadOnlyList<int> coarserSteps)
    {
        var frequencies = Enumerable.Range(1, 63)
            .Where(i => ZigZag[i] / 8 + ZigZag[i] % 8 <= MaxDiagonal && coarserSteps[i] >= MinStepRatio * steps[i])
            .Select(i => (Row: ZigZag[i] / 8, Column: ZigZag[i] % 8, Step: steps[i], Coarser: coarserSteps[i], Chance: ChanceOfHit(steps[i], coarserSteps[i])))
            .Where(f => f.Chance <= MaxChance)
            .ToArray();
        if (frequencies.Length == 0)
            return false;

        long samples = 0, hits = 0;
        double expected = 0;
        var block = new double[8, 8];
        for (int top = 0; top + 8 <= luma.Length / width; top += 8)
            for (int left = 0; left + 8 <= width; left += 8)
            {
                if (!ReadBlock(luma, width, left, top, block))
                    continue;
                foreach (var f in frequencies)
                {
                    double value = Math.Abs(Transform(block, f.Row, f.Column));
                    if (value <= f.Step / 2.0 + RoundingNoise)
                        continue;
                    samples++;
                    expected += f.Chance;
                    if (IsNearMultiple(value, f.Coarser, f.Step))
                        hits++;
                }
            }
        if (samples < MinSamples)
            return false;
        double rate = (double)hits / samples, chance = expected / samples;
        return rate >= MinHitRate && (rate - chance) / (1 - chance) >= MinAboveChance;
    }

    private static double ChanceOfHit(int step, int coarser) =>
        Enumerable.Range(1, coarser).Count(n => IsNearMultiple(n * step, coarser, step)) / (double)coarser;

    private static bool IsNearMultiple(double value, int coarser, int step)
    {
        double above = value - Math.Floor(value / coarser) * coarser;
        return above <= step * 0.5 + RoundingNoise || coarser - above <= step * RoundingDownShare + RoundingNoise;
    }

    private static bool ReadBlock(byte[] luma, int width, int left, int top, double[,] block)
    {
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                byte value = luma[(top + y) * width + left + x];
                if (value is 0 or 255)
                    return false;
                block[y, x] = value;
            }
        return true;
    }

    private static double Transform(double[,] block, int row, int column)
    {
        double sum = 0;
        for (int y = 0; y < 8; y++)
        {
            double line = 0;
            for (int x = 0; x < 8; x++)
                line += block[y, x] * Cosines[column, x];
            sum += line * Cosines[row, y];
        }
        return sum;
    }

    private static double[,] CreateCosines()
    {
        var cosines = new double[8, 8];
        for (int k = 0; k < 8; k++)
            for (int n = 0; n < 8; n++)
                cosines[k, n] = (k == 0 ? Math.Sqrt(0.125) : 0.5) * Math.Cos((2 * n + 1) * k * Math.PI / 16);
        return cosines;
    }
}
