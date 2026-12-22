using System.Buffers.Binary;
using System.Text;

namespace MediaSorter.Core.Duplicates;

public sealed record HeifLayout(long PictureBytes, long ExtraPictureBytes, bool HasVideo)
{
    private sealed record Box(string Type, int Start, int End);

    public static HeifLayout? Read(byte[] data)
    {
        var top = Boxes(data, 0, data.Length);
        if (top.Find(b => b.Type == "meta") is not { } meta)
            return null;
        var parts = Boxes(data, meta.Start + 4, meta.End);
        if (parts.Find(b => b.Type == "iinf") is not { } items || parts.Find(b => b.Type == "iloc") is not { } locations)
            return null;

        var types = ReadTypes(data, items);
        var sizes = ReadSizes(data, locations);
        var references = parts.Find(b => b.Type == "iref") is { } links ? ReadReferences(data, links) : [];
        var extra = references.Where(r => r.Type is "thmb" or "auxl").Select(r => r.From).ToHashSet();
        extra.UnionWith(references.Where(r => r.Type == "dimg" && extra.Contains(r.From)).SelectMany(r => r.To).ToList());

        long picture = 0, extraPicture = 0;
        foreach (var (id, size) in sizes)
        {
            if (types.GetValueOrDefault(id) is null or "Exif" or "mime" or "uri ")
                continue;
            if (extra.Contains(id))
                extraPicture += size;
            else
                picture += size;
        }
        return picture > 0 ? new HeifLayout(picture, extraPicture, top.Any(b => b.Type == "mpvd")) : null;
    }

    private static List<Box> Boxes(byte[] data, int start, int end)
    {
        var boxes = new List<Box>();
        long at = start;
        while (at + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)at));
            int header = 8;
            if (size == 1 && at + 16 <= end)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan((int)at + 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - at;
            }
            if (size < header || size > end - at)
                break;
            boxes.Add(new Box(Encoding.ASCII.GetString(data, (int)at + 4, 4), (int)at + header, (int)(at + size)));
            at += size;
        }
        return boxes;
    }

    private static Dictionary<long, string> ReadTypes(byte[] data, Box items)
    {
        var types = new Dictionary<long, string>();
        int first = items.Start + (data[items.Start] == 0 ? 6 : 8);
        foreach (var entry in Boxes(data, first, items.End).Where(b => b.Type == "infe"))
        {
            var reader = new Reader(data, entry.Start, entry.End);
            int version = (int)reader.Next(1);
            reader.Next(3);
            if (version < 2)
                continue;
            long id = reader.Next(version == 2 ? 2 : 4);
            reader.Next(2);
            if (reader.Next(4) is var type && !reader.IsPastEnd)
                types[id] = string.Create(4, (uint)type, (text, code) =>
                {
                    for (int i = 0; i < text.Length; i++)
                        text[i] = (char)(byte)(code >> (24 - 8 * i));
                });
        }
        return types;
    }

    private static Dictionary<long, long> ReadSizes(byte[] data, Box locations)
    {
        var sizes = new Dictionary<long, long>();
        var reader = new Reader(data, locations.Start, locations.End);
        int version = (int)reader.Next(1);
        reader.Next(3);
        int widths = (int)reader.Next(2);
        int offsetSize = widths >> 12, lengthSize = (widths >> 8) & 15, baseSize = (widths >> 4) & 15, indexSize = version > 0 ? widths & 15 : 0;
        long count = reader.Next(version < 2 ? 2 : 4);
        for (long i = 0; i < count && !reader.IsPastEnd; i++)
        {
            long id = reader.Next(version < 2 ? 2 : 4);
            if (version > 0)
                reader.Next(2);
            reader.Next(2 + baseSize);
            long extents = reader.Next(2), size = 0;
            for (long e = 0; e < extents && !reader.IsPastEnd; e++)
            {
                reader.Next(indexSize + offsetSize);
                size += reader.Next(lengthSize);
            }
            if (!reader.IsPastEnd)
                sizes[id] = size;
        }
        return sizes;
    }

    private static List<(string Type, long From, List<long> To)> ReadReferences(byte[] data, Box links)
    {
        int idSize = data[links.Start] == 0 ? 2 : 4;
        var references = new List<(string, long, List<long>)>();
        foreach (var link in Boxes(data, links.Start + 4, links.End))
        {
            var reader = new Reader(data, link.Start, link.End);
            long from = reader.Next(idSize), count = reader.Next(2);
            var to = new List<long>();
            for (long i = 0; i < count && !reader.IsPastEnd; i++)
                to.Add(reader.Next(idSize));
            references.Add((link.Type, from, to));
        }
        return references;
    }

    private sealed class Reader(byte[] data, int at, int end)
    {
        private int _at = at;

        public bool IsPastEnd { get; private set; }

        public long Next(int bytes)
        {
            if (_at + bytes > end)
            {
                IsPastEnd = true;
                return 0;
            }
            long value = 0;
            for (int i = 0; i < bytes; i++)
                value = (value << 8) | data[_at++];
            return value;
        }
    }
}
