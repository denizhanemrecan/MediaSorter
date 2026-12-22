using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MediaSorter.Core.Duplicates;

public sealed record TiffLayout(IReadOnlyList<TiffImage> Pages, long OtherImageBytes)
{
    private const int MaxDirectories = 256;
    private const int RawDataOffset = 0x118;
    private const int MaxValues = 1 << 20;

    public long PictureBytes => Pages.Sum(p => p.Bytes);

    public static TiffLayout? ReadPages(byte[] data) =>
        ReadImages(data) is { } images && images.Where(i => i.IsPage).ToList() is { Count: > 0 } pages
            ? new TiffLayout(pages, images.Where(i => !i.IsPage).Sum(i => i.Bytes))
            : null;

    public static TiffLayout? ReadSensorPicture(byte[] data) =>
        ReadImages(data) is { } images && images.MaxBy(i => i.Bytes) is { Bytes: > 0 } sensor
            ? new TiffLayout([sensor], images.Where(i => i != sensor).Sum(i => i.Bytes))
            : null;

    public string HashPictures(byte[] data)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var page in Pages)
        {
            hash.AppendData(BitConverter.GetBytes(((long)page.Width << 32) | (uint)page.Height));
            foreach (var (offset, length) in page.Blocks)
                hash.AppendData(data, (int)offset, (int)length);
        }
        return $"{string.Join('+', Pages.Select(p => p.Settings))} {Convert.ToHexString(hash.GetHashAndReset())}";
    }

    private static List<TiffImage>? ReadImages(byte[] data)
    {
        if (data.Length < 8 || data[0] != data[1] || data[0] is not ((byte)'I' or (byte)'M'))
            return null;
        var reader = new Reader(data, data[0] == (byte)'I');
        var images = new List<TiffImage>();
        var pending = new Queue<(long Offset, bool IsMain)>([(reader.Long(4), true)]);
        var seen = new HashSet<long>();
        while (pending.TryDequeue(out var next) && seen.Count < MaxDirectories)
        {
            if (next.Offset < 8 || next.Offset + 2 > data.Length || !seen.Add(next.Offset))
                continue;
            var tags = reader.Directory(next.Offset, out long following);
            if (next.IsMain)
                pending.Enqueue((following, true));
            foreach (var child in tags.GetValueOrDefault(0x14A, []))
                pending.Enqueue((child, false));

            int width = (int)First(tags, 0x100), height = (int)First(tags, 0x101);
            bool isPage = next.IsMain && (First(tags, 0xFE) & 1) == 0;
            var settings = $"{First(tags, 0x103)}/{First(tags, 0x102)}/{First(tags, 0x106)}/{First(tags, 0x115)}/{First(tags, 0x112)}";
            if (First(tags, RawDataOffset) is > 0 and var rawData && rawData < data.Length)
            {
                images.Add(new TiffImage(width, height, false, settings, [(rawData, data.Length - rawData)]));
                continue;
            }
            foreach (var (offsets, lengths) in new[] { (0x111, 0x117), (0x144, 0x145), (0x201, 0x202) })
            {
                var blocks = tags.GetValueOrDefault(offsets, []).Zip(tags.GetValueOrDefault(lengths, []))
                    .Where(b => b.First > 0 && b.Second > 0 && b.First + b.Second <= data.Length)
                    .Select(b => (b.First, b.Second))
                    .ToList();
                if (blocks.Count > 0)
                    images.Add(new TiffImage(width, height, isPage && offsets != 0x201, settings, blocks));
            }
        }
        return images;
    }

    private static long First(Dictionary<int, long[]> tags, int tag) => tags.TryGetValue(tag, out var values) && values.Length > 0 ? values[0] : 0;

    private sealed class Reader(byte[] data, bool littleEndian)
    {
        public long Long(long at) => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)at));

        private int Short(long at) => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)at)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)at));

        public Dictionary<int, long[]> Directory(long at, out long following)
        {
            var tags = new Dictionary<int, long[]>();
            int count = Short(at);
            long end = at + 2 + 12L * count;
            following = end + 4 <= data.Length ? Long(end) : 0;
            for (long entry = at + 2; entry < end && entry + 12 <= data.Length; entry += 12)
            {
                int size = Short(entry + 2) switch { 3 => 2, 4 or 13 => 4, _ => 0 };
                long values = Long(entry + 4);
                if (size == 0 || values is 0 or > MaxValues)
                    continue;
                long start = values * size <= 4 ? entry + 8 : Long(entry + 8);
                if (start + values * size > data.Length)
                    continue;
                tags[Short(entry)] = Enumerable.Range(0, (int)values).Select(i => size == 2 ? Short(start + 2 * i) : Long(start + 4L * i)).ToArray();
            }
            return tags;
        }
    }
}

public sealed record TiffImage(int Width, int Height, bool IsPage, string Settings, IReadOnlyList<(long Offset, long Length)> Blocks)
{
    public long Bytes { get; } = Blocks.Sum(b => b.Length);
}
