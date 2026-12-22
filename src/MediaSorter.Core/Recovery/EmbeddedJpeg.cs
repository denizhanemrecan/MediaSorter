using MediaSorter.Core.Tools;
using System.Buffers.Binary;

namespace MediaSorter.Core.Recovery;

public readonly record struct JpegSpan(int Offset, int Length, int Width, int Height);

public static class EmbeddedJpeg
{
    private const int MinSide = 32;
    private const int MinBytes = 1024;
    private const int MaxHeaderSegments = 64;
    private const byte Lossless = 0xC3;

    public static List<JpegSpan> Find(ReadOnlySpan<byte> data, int from = 0)
    {
        var found = new List<JpegSpan>();
        int p = from;
        while (p + 3 < data.Length)
        {
            int hit = data[p..].IndexOf([(byte)0xFF, (byte)0xD8, (byte)0xFF]);
            if (hit < 0)
                break;
            int start = p + hit;
            if (TryRead(data, start) is { } jpeg)
            {
                found.Add(jpeg);
                p = start + jpeg.Length;
            }
            else
            {
                p = start + 1;
            }
        }
        return found;
    }

    public static async Task<IReadOnlyList<string>> ExtractAsync(string path, string outputDirectory, CancellationToken ct)
    {
        var data = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        var spans = Find(data, from: 1);
        if (spans.Count == 0)
            return [];

        Directory.CreateDirectory(outputDirectory);
        var stem = Path.GetFileNameWithoutExtension(path).Trim();
        var timestamp = File.GetLastWriteTime(path);
        var outputs = new List<string>(spans.Count);
        foreach (var s in spans)
        {
            var output = FreePath.For(Path.Combine(outputDirectory, $"{stem}_at{s.Offset:X}_{s.Width}x{s.Height}.jpg"));
            await using (var fs = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
                await fs.WriteAsync(data.AsMemory(s.Offset, s.Length), ct).ConfigureAwait(false);
            File.SetLastWriteTime(output, timestamp);
            outputs.Add(output);
        }
        return outputs;
    }

    private static JpegSpan? TryRead(ReadOnlySpan<byte> data, int start)
    {
        int p = start + 2;
        int width = 0, height = 0;
        for (int segment = 0; segment < MaxHeaderSegments; segment++)
        {
            while (p < data.Length && data[p] == 0xFF && p + 1 < data.Length && data[p + 1] == 0xFF)
                p++;
            if (p + 4 > data.Length || data[p] != 0xFF)
                return null;
            byte marker = data[p + 1];
            if (marker is 0x00 or 0xD8 or 0xD9 or (>= 0xD0 and <= 0xD7))
                return null;
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[(p + 2)..]);
            if (length < 2 || p + 2 + length > data.Length)
                return null;
            if (marker == Lossless)
                return null;
            if (IsFrameHeader(marker) && length >= 7)
            {
                height = BinaryPrimitives.ReadUInt16BigEndian(data[(p + 5)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(data[(p + 7)..]);
            }
            p += 2 + length;
            if (marker != 0xDA)
                continue;
            if (width < MinSide || height < MinSide)
                return null;
            int end = ScanEntropyData(data, p);
            if (end < 0 || end - start < MinBytes)
                return null;
            return new JpegSpan(start, end - start, width, height);
        }
        return null;
    }

    private static int ScanEntropyData(ReadOnlySpan<byte> data, int p)
    {
        while (p + 1 < data.Length)
        {
            int ff = data[p..].IndexOf((byte)0xFF);
            if (ff < 0 || p + ff + 1 >= data.Length)
                return -1;
            p += ff;
            byte next = data[p + 1];
            if (next == 0xD9)
                return p + 2;
            if (next is 0x00 or 0xFF or (>= 0xD0 and <= 0xD7))
            {
                p += next == 0xFF ? 1 : 2;
                continue;
            }
            if (next is 0xC4 or 0xDA or 0xDB or 0xDD && p + 4 <= data.Length)
            {
                p += 2 + BinaryPrimitives.ReadUInt16BigEndian(data[(p + 2)..]);
                continue;
            }
            return -1;
        }
        return -1;
    }

    private static bool IsFrameHeader(byte marker) =>
        marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;
}
