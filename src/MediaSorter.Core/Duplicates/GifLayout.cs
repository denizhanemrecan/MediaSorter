namespace MediaSorter.Core.Duplicates;

public sealed record GifLayout(int Frames, long InfoBytes, int End)
{
    public static GifLayout? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14)
            return null;
        int at = 13 + ColorTableSize(data[10]);
        int frames = 0;
        long info = 0;
        while (at < data.Length)
        {
            int start = at;
            switch (data[at])
            {
                case 0x3B:
                    return new GifLayout(frames, info, at + 1);
                case 0x2C when at + 10 < data.Length:
                    frames++;
                    at = SkipBlocks(data, at + 11 + ColorTableSize(data[at + 9]));
                    break;
                case 0x21 when at + 2 < data.Length:
                    at = SkipBlocks(data, at + 2);
                    if (data[start + 1] is 0xFE or 0xFF)
                        info += at - start;
                    break;
                default:
                    return new GifLayout(frames, info, at);
            }
        }
        return new GifLayout(frames, info, data.Length);
    }

    private static int ColorTableSize(byte flags) => (flags & 0x80) == 0 ? 0 : 3 << ((flags & 7) + 1);

    private static int SkipBlocks(ReadOnlySpan<byte> data, int at)
    {
        while (at < data.Length && data[at] != 0)
            at += 1 + data[at];
        return Math.Min(at + 1, data.Length);
    }
}
