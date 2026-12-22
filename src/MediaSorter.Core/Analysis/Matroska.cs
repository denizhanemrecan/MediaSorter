using System.Buffers.Binary;

namespace MediaSorter.Core.Analysis;

internal static class Matroska
{
    private const uint Header = 0x1A45DFA3, Segment = 0x18538067, Info = 0x1549A966, Cluster = 0x1F43B675, DateUtc = 0x4461;
    private static readonly DateTime Epoch = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly record struct Element(uint Id, int Body, long? Size)
    {
        public long? End => Body + Size;
    }

    public static DateTime? CreatedUtc(ReadOnlySpan<byte> head)
    {
        if (FindSegment(head) is not { } segment || Find(head, segment.Body, segment.End, Info) is not { } info
            || Find(head, info.Body, info.End, DateUtc) is not { Size: 8 } date || date.Body + 8 > head.Length)
            return null;
        long nanoseconds = BinaryPrimitives.ReadInt64BigEndian(head[date.Body..]);
        return Epoch.AddTicks(nanoseconds / 100);
    }

    public static long? DeclaredLength(ReadOnlySpan<byte> head) => FindSegment(head)?.End;

    private static Element? FindSegment(ReadOnlySpan<byte> head) =>
        ReadElement(head, 0) is { Id: Header, End: { } end } && end < head.Length ? Find(head, (int)end, null, Segment) : null;

    private static Element? Find(ReadOnlySpan<byte> data, int from, long? end, uint id)
    {
        long p = from;
        while (p < Math.Min(end ?? data.Length, data.Length) && ReadElement(data, (int)p) is { } element)
        {
            if (element.Id == id)
                return element;
            if (element.Id == Cluster || element.End is not { } next)
                return null;
            p = next;
        }
        return null;
    }

    private static Element? ReadElement(ReadOnlySpan<byte> data, int p)
    {
        int idLength = LengthAt(data, p, 4);
        if (idLength == 0)
            return null;
        uint id = 0;
        for (int i = 0; i < idLength; i++)
            id = id << 8 | data[p + i];

        int start = p + idLength;
        int sizeLength = LengthAt(data, start, 8);
        if (sizeLength == 0)
            return null;
        long size = data[start] & (0xFF >> sizeLength);
        for (int i = 1; i < sizeLength; i++)
            size = size << 8 | data[start + i];
        bool isUnknown = size == (1L << 7 * sizeLength) - 1;
        return new Element(id, start + sizeLength, isUnknown ? null : size);
    }

    private static int LengthAt(ReadOnlySpan<byte> data, int p, int max)
    {
        if (p >= data.Length || data[p] == 0)
            return 0;
        int length = System.Numerics.BitOperations.LeadingZeroCount((uint)data[p]) - 23;
        return length <= max && p + length <= data.Length ? length : 0;
    }
}
