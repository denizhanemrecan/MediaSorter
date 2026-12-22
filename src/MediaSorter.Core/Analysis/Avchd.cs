namespace MediaSorter.Core.Analysis;

internal static class Avchd
{
    private const int PayloadBytes = 184, HeaderBytes = 4, MaxTagBytes = 256;
    private const byte YearAndMonth = 0x18, DayAndTime = 0x19;

    public static DateTime? RecordedAt(ReadOnlySpan<byte> head, bool hasTimecodes)
    {
        foreach (var stream in SplitStreams(head, hasTimecodes).Values)
            if (FindDate(stream.ToArray()) is { } date)
                return date;
        return null;
    }

    private static Dictionary<int, MemoryStream> SplitStreams(ReadOnlySpan<byte> head, bool hasTimecodes)
    {
        int prefix = hasTimecodes ? 4 : 0;
        int packet = prefix + HeaderBytes + PayloadBytes;
        var streams = new Dictionary<int, MemoryStream>();
        for (int p = prefix; p + HeaderBytes + PayloadBytes <= head.Length && head[p] == 0x47; p += packet)
        {
            int id = (head[p + 1] & 0x1F) << 8 | head[p + 2];
            bool hasPayload = (head[p + 3] & 0x10) != 0;
            int skipped = (head[p + 3] & 0x20) != 0 ? 1 + head[p + HeaderBytes] : 0;
            if (!hasPayload || skipped >= PayloadBytes)
                continue;
            if (!streams.TryGetValue(id, out var stream))
                streams[id] = stream = new MemoryStream();
            stream.Write(head.Slice(p + HeaderBytes + skipped, PayloadBytes - skipped));
        }
        return streams;
    }

    private static DateTime? FindDate(ReadOnlySpan<byte> video)
    {
        int at = video.IndexOf("MDPM"u8);
        if (at < 0)
            return null;
        var tags = WithoutEscapes(video.Slice(at + 4, Math.Min(MaxTagBytes, video.Length - at - 4)));
        byte[]? month = null, time = null;
        for (int i = 0; tags.Length > 0 && i < tags[0] && 1 + i * 5 + 5 <= tags.Length; i++)
        {
            var value = tags.AsSpan(1 + i * 5 + 1, 4).ToArray();
            if (tags[1 + i * 5] == YearAndMonth) month = value;
            if (tags[1 + i * 5] == DayAndTime) time = value;
        }
        if (month is null || time is null)
            return null;
        try
        {
            return new DateTime(Decimal(month[1]) * 100 + Decimal(month[2]), Decimal(month[3]), Decimal(time[0]), Decimal(time[1]), Decimal(time[2]), Decimal(time[3]));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static byte[] WithoutEscapes(ReadOnlySpan<byte> data)
    {
        var plain = new List<byte>(data.Length);
        int zeros = 0;
        foreach (var b in data)
        {
            if (zeros >= 2 && b == 3)
            {
                zeros = 0;
                continue;
            }
            zeros = b == 0 ? zeros + 1 : 0;
            plain.Add(b);
        }
        return [.. plain];
    }

    private static int Decimal(byte packed) => (packed >> 4) * 10 + (packed & 0xF);
}
