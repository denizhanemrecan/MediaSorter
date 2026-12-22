using System.Numerics;
using System.Runtime.InteropServices;

namespace MediaSorter.Core.Duplicates;

public sealed class ImageFingerprint
{
    public const int Side = 32;

    private const double MinContrast = 4;
    private const double MaxAspectDifference = 0.03;
    private const double MinCorrelation = 0.99;
    private const double MaxCellDifferenceInDeviations = 0.75;

    private readonly float[] _cells;
    private readonly double _aspect;

    private ImageFingerprint(float[] cells, double aspect)
    {
        _cells = cells;
        _aspect = aspect;
    }

    public static ImageFingerprint? Create(ReadOnlySpan<byte> gray, int width, int height)
    {
        if (gray.Length != Side * Side || width <= 0 || height <= 0)
            return null;
        double mean = 0, variance = 0;
        foreach (var v in gray)
            mean += v;
        mean /= gray.Length;
        foreach (var v in gray)
            variance += (v - mean) * (v - mean);
        double deviation = Math.Sqrt(variance / gray.Length);
        if (deviation < MinContrast)
            return null;
        var cells = new float[gray.Length];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = (float)((gray[i] - mean) / deviation);
        return new ImageFingerprint(cells, (double)width / height);
    }

    public double? Match(ImageFingerprint other)
    {
        double correlation = RoughMatch(other);
        if (correlation < MinCorrelation)
            return null;
        for (int i = 0; i < _cells.Length; i++)
            if (Math.Abs(_cells[i] - other._cells[i]) > MaxCellDifferenceInDeviations)
                return null;
        return Math.Min(correlation, 1);
    }

    public static bool HasSameShape(int width, int height, int otherWidth, int otherHeight) =>
        Math.Abs((double)width / height / ((double)otherWidth / otherHeight) - 1) <= MaxAspectDifference;

    public double RoughMatch(ImageFingerprint other)
    {
        if (Math.Abs(_aspect / other._aspect - 1) > MaxAspectDifference)
            return 0;
        var a = MemoryMarshal.Cast<float, Vector<float>>(_cells);
        var b = MemoryMarshal.Cast<float, Vector<float>>(other._cells);
        var sum = Vector<float>.Zero;
        for (int i = 0; i < a.Length; i++)
            sum += a[i] * b[i];
        return Vector.Sum(sum) / _cells.Length;
    }
}
