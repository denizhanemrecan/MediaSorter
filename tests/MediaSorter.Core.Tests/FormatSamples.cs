using System.Buffers.Binary;
using System.Text;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

internal sealed class FormatSamples(TempFolder temp)
{
    private static readonly string[] TiffRaws = ["nef", "nrw", "arw", "srf", "sr2", "dng", "pef", "srw", "erf", "kdc", "3fr", "cr2", "rw2", "orf", "dcr", "mef", "mos", "iiq", "raw", "rwl"];

    private static readonly (string Format, string[] Extensions)[] Formats =
    [
        ("JPEG", ["jpg", "jpeg", "jpe", "jfif"]), ("PNG", ["png"]), ("GIF", ["gif"]), ("WEBP", ["webp"]), ("BMP", ["bmp"]), ("TIFF", ["tif", "tiff"]),
        ("HEIC", ["heic", "heif", "hif"]), ("AVIF", ["avif"]), ("JXL", ["jxl"]), ("RAW", [.. TiffRaws, "raf"]), ("CR3", ["cr3"]),
        ("MOV", ["mov", "qt"]), ("MP4", ["mp4"]), ("M4V", ["m4v"]), ("3GP", ["3gp", "3g2", "3gpp"]), ("AVI", ["avi", "divx"]), ("MKV", ["mkv"]), ("WEBM", ["webm"]),
        ("ASF", ["wmv", "asf"]), ("FLV", ["flv"]), ("MPEG-PS", ["mpg", "mpeg", "vob", "mpe", "mod"]), ("MPEG-TS", ["ts", "m2t", "tod"]), ("M2TS", ["m2ts", "mts"])
    ];

    public static (string Format, string Sample) For(string extension)
    {
        var known = Formats.FirstOrDefault(f => f.Extensions.Contains(extension));
        Assert.True(known.Format is not null, $".{extension} is detected but has no sample");
        return (known.Format, known.Format == "RAW" ? extension : known.Extensions[0]);
    }

    public static bool IsVideo(string sample) => sample is "mov" or "mp4" or "m4v" or "3gp" or "avi" or "mkv" or "webm" or "wmv" or "flv" or "mpg" or "ts" or "m2ts";

    private const int RawEntries = 7, RawHeaderBytes = 8 + 2 + RawEntries * 12 + 4;
    public const int PhotoWidth = 640, PhotoHeight = 480;

    private readonly FfmpegTools _ffmpeg = FfmpegTools.Locate()!;

    public async Task PhotoAsync(string extension, string path, bool half)
    {
        var scene = temp.At("scene.png");
        if (!File.Exists(scene))
            File.WriteAllBytes(scene, SampleMedia.Png(width: PhotoWidth, height: PhotoHeight));
        string[] input = ["-i", scene, "-vf", half ? "scale=iw/2:ih/2:flags=area" : "null", "-frames:v", "1"];
        switch (extension)
        {
            case "heic":
                await RunAsync([.. input, "-c:v", "libx265", "-crf", "8", "-pix_fmt", "yuv420p", "-x265-params", "log-level=none", "-tag:v", "hvc1", path + ".mp4"]);
                File.WriteAllBytes(path, Heic(File.ReadAllBytes(path + ".mp4"), half ? PhotoWidth / 2 : PhotoWidth, half ? PhotoHeight / 2 : PhotoHeight));
                File.Delete(path + ".mp4");
                break;
            case "avif":
                await RunAsync([.. input, "-c:v", "libaom-av1", "-crf", "10", "-cpu-used", "8", "-still-picture", "1", "-pix_fmt", "yuv420p", path]);
                break;
            case "jxl" when !await EncodesJpegXlAsync():
                File.WriteAllBytes(path, [.. File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "sample.jxl")), half ? (byte)1 : (byte)0]);
                break;
            case "jxl":
                await RunAsync([.. input, "-c:v", "libjxl", "-distance", "1", path]);
                File.WriteAllBytes(path, [.. Box("JXL ", [0x0D, 0x0A, 0x87, 0x0A]), .. Box("ftyp", [.. "jxl "u8, 0, 0, 0, 0, .. "jxl "u8]), .. Box("jxlc", File.ReadAllBytes(path))]);
                break;
            case "raf" or "cr3":
            case var raw when TiffRaws.Contains(raw):
                await RunAsync([.. input, "-q:v", "2", path + ".jpg"]);
                File.WriteAllBytes(path, Raw(extension, File.ReadAllBytes(path + ".jpg"), sensorBytes: half ? 22_500 : 90_000));
                File.Delete(path + ".jpg");
                break;
            default:
                await RunAsync([.. input, "-q:v", extension == "webp" ? "95" : "2", path]);
                break;
        }
    }

    public async Task VideoAsync(string extension, string path, bool half, string? lateScene = null)
    {
        string[] codec = extension switch
        {
            "webm" => ["-c:v", "libvpx-vp9", "-b:v", "800k", "-deadline", "realtime", "-cpu-used", "8"],
            "wmv" => ["-c:v", "wmv2", "-q:v", "4"],
            "flv" => ["-c:v", "flv", "-q:v", "4"],
            "mpg" or "ts" or "m2ts" => ["-c:v", "mpeg2video", "-q:v", "4"],
            _ => ["-c:v", "mpeg4", "-q:v", "4"]
        };
        string[] sound = extension switch { "webm" => ["libopus"], "wmv" => ["wmav2"], "mpg" or "ts" or "m2ts" => ["mp2"], _ => ["aac"] };
        string[] rate = extension == "flv" ? ["-ar", "44100"] : ["-ar", "48000"];
        string[] picture = lateScene is null
            ? ["-vf", half ? "scale=320:180:flags=area" : "null"]
            : ["-loop", "1", "-t", "4", "-i", lateScene, "-filter_complex", "[0]scale=640:480[start];[start][2]overlay=enable='gte(t,2.2)',format=yuv420p"];
        await RunAsync(["-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=4", "-f", "lavfi", "-i", "sine=duration=4",
            .. picture, .. codec, "-c:a", .. sound, .. rate, "-fflags", "+bitexact", "-flags:v", "+bitexact", "-flags:a", "+bitexact", path]);
    }

    public static byte[] WithOtherInfo(string extension, byte[] file) => extension switch
    {
        "heic" or "avif" or "cr3" or "mov" or "mp4" or "m4v" or "3gp" => [.. file, .. Box("free", new byte[40])],
        "jxl" when file.AsSpan().IndexOf("jxlc"u8) is > 0 and var picture => [.. file[..(picture - 4)], .. Box("xml ", new byte[40]), .. file[(picture - 4)..]],
        "ts" => [.. file, .. NullPacket()],
        "m2ts" => [.. file, 0, 0, 0, 0, .. NullPacket()],
        "mkv" or "webm" => [.. file, 0xEC, 0x88, .. new byte[8]],
        "rw2" => [.. file[..RawHeaderBytes], 1, .. file[(RawHeaderBytes + 1)..]],
        "flv" => [.. file, 18, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 14],
        "mpg" => [.. file, 0, 0, 1, 0xBE, 0, 20, .. Enumerable.Repeat((byte)0xFF, 20)],
        _ => [.. file, .. new byte[48]]
    };

    private async Task<bool> EncodesJpegXlAsync() =>
        (await _ffmpeg.RunFfmpegAsync(["-encoders"], CancellationToken.None)).StdOut.Contains("libjxl", StringComparison.Ordinal);

    private static byte[] NullPacket() => [0x47, 0x1F, 0xFF, 0x10, .. Enumerable.Repeat((byte)0xFF, 184)];

    private static byte[] Raw(string extension, byte[] preview, int sensorBytes)
    {
        var sensor = new byte[sensorBytes];
        new Random(preview.Length).NextBytes(sensor);
        if (extension == "cr3")
            return [.. Box("ftyp", [.. "crx "u8, 0, 0, 0, 1, .. "crx isom"u8]), .. Box("moov", new byte[16]), .. Box("uuid", [.. new byte[16], .. preview]), .. Box("mdat", sensor)];
        if (extension == "raf")
        {
            var header = new byte[160];
            "FUJIFILMCCD-RAW "u8.CopyTo(header);
            int[] places = [header.Length, preview.Length, header.Length + preview.Length, 0, header.Length + preview.Length, sensor.Length];
            for (int i = 0; i < places.Length; i++)
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(84 + 4 * i), places[i]);
            return [.. header, .. preview, .. sensor];
        }

        int start = extension == "cr2" ? 16 : 8;
        const int entries = RawEntries;
        int data = start + 2 + entries * 12 + 4;
        byte[] note = new byte[4];
        bool sensorIsLast = extension == "rw2";
        int previewAt = data + note.Length + (sensorIsLast ? 0 : sensor.Length), sensorAt = data + note.Length + (sensorIsLast ? preview.Length : 0);
        var head = new byte[data];
        (extension switch { "rw2" => "IIU\0"u8, "orf" => "IIRO"u8, _ => "II*\0"u8 }).CopyTo(head);
        head[4] = (byte)start;
        if (extension == "cr2")
            "CR\x02\0"u8.CopyTo(head.AsSpan(8));
        head[start] = entries;
        (int Tag, int Value)[] tags = [(0x100, PhotoWidth), (0x101, PhotoHeight), (0x103, 1), (sensorIsLast ? 0x118 : 0x111, sensorAt), (0x117, sensor.Length), (0x201, previewAt), (0x202, preview.Length)];
        for (int i = 0; i < entries; i++)
        {
            var entry = head.AsSpan(start + 2 + i * 12);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)tags[i].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], 4);
            BinaryPrimitives.WriteInt32LittleEndian(entry[4..], 1);
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], tags[i].Value);
        }
        return sensorIsLast ? [.. head, .. note, .. preview, .. sensor] : [.. head, .. note, .. sensor, .. preview];
    }

    private static byte[] Heic(byte[] movie, int width, int height)
    {
        var decoder = BoxAt(movie, "hvcC");
        var picture = BoxAt(movie, "mdat")[8..];
        byte[] FullBox(string type, byte version, byte[] body) => Box(type, [version, 0, 0, 0, .. body]);
        byte[] Meta(int at) => FullBox("meta", 0,
        [
            .. FullBox("hdlr", 0, [0, 0, 0, 0, .. "pict"u8, .. new byte[13]]),
            .. FullBox("pitm", 0, [0, 1]),
            .. FullBox("iloc", 0, [0x44, 0, 0, 1, 0, 1, 0, 0, 0, 1, .. Number(at), .. Number(picture.Length)]),
            .. FullBox("iinf", 0, [0, 1, .. FullBox("infe", 2, [0, 1, 0, 0, .. "hvc1"u8, 0])]),
            .. Box("iprp", [.. Box("ipco", [.. decoder, .. FullBox("ispe", 0, [.. Number(width), .. Number(height)])]), .. FullBox("ipma", 0, [0, 0, 0, 1, 0, 1, 2, 0x81, 2])])
        ]);
        var start = Box("ftyp", [.. "heic"u8, 0, 0, 0, 0, .. "mif1heic"u8]);
        return [.. start, .. Meta(start.Length + Meta(0).Length + 8), .. Box("mdat", picture)];
    }

    private static byte[] BoxAt(byte[] file, string type)
    {
        int at = file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(type)) - 4;
        return file[at..(at + BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at)))];
    }

    private static byte[] Box(string type, byte[] body) => [.. Number(8 + body.Length), .. Encoding.ASCII.GetBytes(type), .. body];

    private static byte[] Number(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    public static async Task<string> DescribeStreamsAsync(params string[] paths)
    {
        var text = new StringBuilder();
        foreach (var path in paths)
        {
            var r = await FfmpegTools.Locate()!.RunFfmpegAsync(["-v", "error", "-i", path, "-map", "0:V", "-map", "0:a?", "-c", "copy", "-f", "framehash", "-hash", "crc32", "-"], CancellationToken.None);
            var lines = r.StdOut.Split('\n').Where(l => l.Length > 0 && l[0] != '#').ToList();
            foreach (var stream in lines.GroupBy(l => l.Split(',')[0]))
                text.Append($" s{stream.Key}:{stream.Count()} {string.Join('/', stream.Take(2).Concat(stream.TakeLast(1)).Select(l => string.Concat(l.Split(',').Skip(1).Select(p => p.Trim() + ","))))}");
            text.Append($" exit {r.ExitCode} err '{r.StdErr.Trim()}' ;");
        }
        return text.ToString();
    }

    private async Task RunAsync(string[] args)
    {
        var result = await _ffmpeg.RunFfmpegAsync(["-v", "error", "-y", .. args], CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
    }
}
