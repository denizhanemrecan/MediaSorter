using System.Buffers.Binary;
using System.Text;

namespace MediaSorter.Core.Analysis;

public sealed record TiffStructure(long DataEnd, string Make, bool IsDng, bool HasSensorData, int Orientation)
{
    private const int MaxDirectories = 64;
    private const int MaxEntries = 1024;
    private const int MaxValues = 200_000;
    private const int MaxMakeLength = 64;
    private const uint NotStored = uint.MaxValue;
    private const uint ColorFilterArray = 32803;

    private const ushort Photometric = 0x0106, MakeTag = 0x010F, OrientationTag = 0x0112, StripOffsets = 0x0111, StripSizes = 0x0117, TileOffsets = 0x0144, TileSizes = 0x0145,
        SubDirectories = 0x014A, JpegOffset = 0x0201, JpegSize = 0x0202, DngVersion = 0xC612;

    private readonly record struct Entry(ushort Type, uint Count, byte[] Inline);

    public static TiffStructure? Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Read(file);
    }

    public static TiffStructure? Read(Stream file)
    {
        try
        {
            return new Walker(file).Walk();
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    private sealed class Walker(Stream file)
    {
        private bool _bigEndian;

        public TiffStructure? Walk()
        {
            var header = ReadAt(0, 8);
            _bigEndian = header[0] == (byte)'M';
            long dataEnd = 0;
            var make = "";
            bool isDng = false, hasSensorData = false;
            int orientation = 1;
            var pending = new Queue<uint>([U32(header.AsSpan(4))]);
            var visited = new HashSet<uint>();
            while (pending.TryDequeue(out var offset) && visited.Count < MaxDirectories)
            {
                if (offset == 0 || !visited.Add(offset))
                    continue;
                if (offset + 2 > file.Length)
                    return new TiffStructure(offset + 2L, make, isDng, hasSensorData, orientation);
                var entries = ReadDirectory(offset, out var next);
                pending.Enqueue(next);
                foreach (var sub in Values(entries, SubDirectories))
                    pending.Enqueue(sub);
                dataEnd = Math.Max(dataEnd, EndOf(entries, StripOffsets, StripSizes));
                dataEnd = Math.Max(dataEnd, EndOf(entries, TileOffsets, TileSizes));
                dataEnd = Math.Max(dataEnd, EndOf(entries, JpegOffset, JpegSize));
                isDng |= entries.ContainsKey(DngVersion);
                hasSensorData |= Values(entries, Photometric) is [ColorFilterArray];
                if (visited.Count > 1)
                    continue;
                make = Text(entries, MakeTag);
                orientation = Values(entries, OrientationTag) is [var turned, ..] ? (int)turned : 1;
            }
            return new TiffStructure(dataEnd, make, isDng, hasSensorData, orientation);
        }

        private Dictionary<ushort, Entry> ReadDirectory(uint offset, out uint next)
        {
            int count = Math.Min((int)U16(ReadAt(offset, 2)), MaxEntries);
            var body = ReadAt(offset + 2L, count * 12 + 4);
            var entries = new Dictionary<ushort, Entry>();
            for (int i = 0; i < count; i++)
            {
                var entry = body.AsSpan(i * 12, 12);
                entries.TryAdd(U16(entry), new Entry(U16(entry[2..]), U32(entry[4..]), entry[8..].ToArray()));
            }
            next = U32(body.AsSpan(count * 12));
            return entries;
        }

        private long EndOf(Dictionary<ushort, Entry> entries, ushort offsetsTag, ushort sizesTag)
        {
            var offsets = Values(entries, offsetsTag);
            var sizes = Values(entries, sizesTag);
            long end = 0;
            for (int i = 0; i < Math.Min(offsets.Length, sizes.Length); i++)
                if (offsets[i] != NotStored)
                    end = Math.Max(end, (long)offsets[i] + sizes[i]);
            return end;
        }

        private uint[] Values(Dictionary<ushort, Entry> entries, ushort tag)
        {
            if (!entries.TryGetValue(tag, out var entry) || entry.Count is 0 or > MaxValues)
                return [];
            int width = entry.Type switch { 3 => 2, 4 or 13 => 4, _ => 0 };
            if (width == 0)
                return [];
            var data = Data(entry, width);
            var values = new uint[entry.Count];
            for (int i = 0; i < values.Length; i++)
                values[i] = width == 2 ? U16(data.AsSpan(i * 2)) : U32(data.AsSpan(i * 4));
            return values;
        }

        private string Text(Dictionary<ushort, Entry> entries, ushort tag) =>
            entries.TryGetValue(tag, out var entry) && entry is { Type: 2, Count: > 0 and <= MaxMakeLength }
                ? Encoding.ASCII.GetString(Data(entry, 1)).TrimEnd('\0', ' ')
                : "";

        private byte[] Data(Entry entry, int width)
        {
            int length = (int)entry.Count * width;
            return length <= 4 ? entry.Inline : ReadAt(U32(entry.Inline), length);
        }

        private byte[] ReadAt(long offset, int count)
        {
            var buffer = new byte[count];
            file.Position = offset;
            file.ReadExactly(buffer);
            return buffer;
        }

        private ushort U16(ReadOnlySpan<byte> b) => _bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(b) : BinaryPrimitives.ReadUInt16LittleEndian(b);
        private uint U32(ReadOnlySpan<byte> b) => _bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(b) : BinaryPrimitives.ReadUInt32LittleEndian(b);
    }
}
