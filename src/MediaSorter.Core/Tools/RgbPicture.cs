namespace MediaSorter.Core.Tools;

public sealed record RgbPicture(byte[] Pixels, int Width, int Height)
{
    public const int Channels = 3;

    public int LongSide => Math.Max(Width, Height);

    public static RgbPicture? FromPortablePixmap(byte[] file)
    {
        if (!file.AsSpan().StartsWith("P6"u8))
            return null;
        int at = 2;
        int width = NextNumber(file, ref at), height = NextNumber(file, ref at), brightest = NextNumber(file, ref at);
        at++;
        long expected = (long)width * height * Channels;
        return expected > 0 && brightest == byte.MaxValue && file.Length - at >= expected
            ? new RgbPicture(file[at..(at + (int)expected)], width, height)
            : null;
    }

    public RgbPicture ShrunkTo(int longSide)
    {
        if (LongSide <= longSide)
            return this;
        int width = Math.Max(1, Width * longSide / LongSide), height = Math.Max(1, Height * longSide / LongSide);
        var small = new byte[width * height * Channels];
        Span<int> sums = stackalloc int[Channels];
        for (int y = 0; y < height; y++)
        {
            int top = y * Height / height, bottom = Math.Max(top + 1, (y + 1) * Height / height);
            for (int x = 0; x < width; x++)
            {
                int left = x * Width / width, right = Math.Max(left + 1, (x + 1) * Width / width);
                sums.Clear();
                for (int row = top; row < bottom; row++)
                {
                    int source = (row * Width + left) * Channels;
                    for (int column = left; column < right; column++)
                        for (int channel = 0; channel < Channels; channel++)
                            sums[channel] += Pixels[source++];
                }
                int count = (bottom - top) * (right - left);
                for (int channel = 0; channel < Channels; channel++)
                    small[(y * width + x) * Channels + channel] = (byte)((sums[channel] + count / 2) / count);
            }
        }
        return new RgbPicture(small, width, height);
    }

    public float Sample(float x, float y, int channel)
    {
        int left = (int)MathF.Floor(x), top = (int)MathF.Floor(y);
        float right = x - left, down = y - top;
        return (At(left, top, channel) * (1 - right) + At(left + 1, top, channel) * right) * (1 - down)
            + (At(left, top + 1, channel) * (1 - right) + At(left + 1, top + 1, channel) * right) * down;
    }

    private float At(int x, int y, int channel) =>
        x < 0 || y < 0 || x >= Width || y >= Height ? 0 : Pixels[(y * Width + x) * Channels + channel];

    private static int NextNumber(byte[] text, ref int at)
    {
        while (at < text.Length && !char.IsAsciiDigit((char)text[at]))
            at++;
        long number = 0;
        while (at < text.Length && char.IsAsciiDigit((char)text[at]) && number < int.MaxValue / 10)
            number = number * 10 + text[at++] - '0';
        return (int)number;
    }
}
