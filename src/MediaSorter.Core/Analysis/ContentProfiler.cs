using MediaSorter.Core.Recovery;

namespace MediaSorter.Core.Analysis;

public sealed record ContentProfile(Defect Defect, int EmbeddedJpegs)
{
    public static readonly ContentProfile Unprofiled = new(Defect.None, 0);
}

public static class ContentProfiler
{
    private const long MaxProfiledBytes = 256L * 1024 * 1024;
    private const int HeaderBytes = 4096;
    private const int BlockBytes = 4096;
    private const double RandomBlockBits = 7.0;
    private const double JunkBlockShare = 0.9;

    public static async Task<ContentProfile> ProfileAsync(string path, FileType type, CancellationToken ct)
    {
        var size = new FileInfo(path).Length;
        if (size > MaxProfiledBytes)
            return ContentProfile.Unprofiled;
        var data = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        return Profile(data, type, FileTypeDetector.HasMediaExtension(path));
    }

    public static ContentProfile Profile(ReadOnlySpan<byte> data, FileType type, bool claimsMedia)
    {
        var body = data.Length > 2 * HeaderBytes ? data[HeaderBytes..] : data;
        var (blank, random) = ClassifyBlocks(body);
        if (blank >= JunkBlockShare)
            return new ContentProfile(Defect.Filled, 0);

        int jpegs = EmbeddedJpeg.Find(data, from: type.Format == "JPEG" ? 1 : 0).Count;
        if (type.Kind != MediaKind.Unknown)
            return new ContentProfile(Defect.None, jpegs);
        if (jpegs > 0)
            return new ContentProfile(Defect.HiddenJpeg, jpegs);
        if (!claimsMedia || blank + random < JunkBlockShare)
            return new ContentProfile(Defect.None, 0);
        return new ContentProfile(blank > random ? Defect.Filled : Defect.Noise, 0);
    }

    private static (double Blank, double Random) ClassifyBlocks(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return (1, 0);
        int blocks = 0, blank = 0, random = 0;
        Span<int> counts = stackalloc int[256];
        for (int p = 0; p < data.Length; p += BlockBytes)
        {
            var block = data.Slice(p, Math.Min(BlockBytes, data.Length - p));
            blocks++;
            if (!block.ContainsAnyExcept(block[0]))
            {
                blank++;
                continue;
            }
            counts.Clear();
            foreach (var b in block)
                counts[b]++;
            if (Entropy(counts, block.Length) >= RandomBlockBits)
                random++;
        }
        return ((double)blank / blocks, (double)random / blocks);
    }

    private static double Entropy(ReadOnlySpan<int> counts, int total)
    {
        double bits = 0;
        foreach (var c in counts)
        {
            if (c == 0)
                continue;
            double p = (double)c / total;
            bits -= p * Math.Log2(p);
        }
        return bits;
    }
}
