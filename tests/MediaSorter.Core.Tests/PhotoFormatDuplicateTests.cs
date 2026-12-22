using System.Buffers.Binary;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Duplicates;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class PhotoFormatDuplicateTests
{
    [FfmpegTheory]
    [InlineData("tif")]
    [InlineData("gif")]
    [InlineData("webp")]
    [InlineData("bmp")]
    public async Task Every_still_format_is_compared_and_explained(string extension)
    {
        using var temp = new TempFolder();
        temp.Write("a.png", SampleMedia.Png());
        await ConvertAsync(temp.At("a.png"), temp.At($"b.{extension}"));

        var report = await FindAsync(temp);

        Assert.Empty(report.OnlyCheckedForIdentical);
        var group = Assert.Single(report.SamePixels.Concat(report.Similar));
        Assert.All(group.Extras.Append(group.Keep), f => Assert.NotNull(f.Makeup));
    }

    [FfmpegFact]
    public async Task Raw_is_matched_to_its_jpeg_through_the_embedded_preview()
    {
        using var temp = new TempFolder();
        temp.Write("a.png", SampleMedia.Png());
        await ConvertAsync(temp.At("a.png"), temp.At("a.jpg"));
        temp.Write("a.nef", Raw(File.ReadAllBytes(temp.At("a.jpg")), sensorSeed: 1));
        temp.Write("same sensor.nef", [.. Raw(File.ReadAllBytes(temp.At("a.jpg")), sensorSeed: 1), .. new byte[500]]);
        File.Delete(temp.At("a.png"));

        var report = await FindAsync(temp);

        Assert.All(Assert.Single(report.SamePixels).Extras, f => Assert.Equal("RAW", f.Type.Format));
        var similar = Assert.Single(report.Similar);
        Assert.Equal(["JPEG", "RAW"], similar.Extras.Append(similar.Keep).Select(f => f.Type.Format).Order());
        var jpeg = similar.Extras.Append(similar.Keep).Single(f => f.Type.Format == "JPEG");
        var raw = similar.Extras.Append(similar.Keep).Single(f => f.Type.Format == "RAW");
        Assert.Contains("RAW", SizeReason.Explain(jpeg, raw, DuplicateKind.Similar).Summary);
    }

    [Fact]
    public void Heic_picture_and_preview_are_measured_apart()
    {
        using var temp = new TempFolder();
        var heic = temp.Write("a.heic", Heic(picture: 5000, preview: 700));

        var makeup = PhotoMakeup.Read(heic, FileTypeDetector.Detect(heic))!;

        Assert.Equal((5000L, 700L), (makeup.PictureBytes, makeup.ExtraBytes));
    }

    [Fact]
    public void Animations_are_told_apart_from_stills()
    {
        using var temp = new TempFolder();
        var still = temp.Write("still.png", SampleMedia.Png());
        var bytes = File.ReadAllBytes(still);
        var animated = temp.Write("animated.png", [.. bytes[..33], 0, 0, 0, 8, .. "acTL"u8, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, .. bytes[33..]]);

        Assert.False(Animation.IsAnimated(still, FileTypeDetector.Detect(still)));
        Assert.True(Animation.IsAnimated(animated, FileTypeDetector.Detect(animated)));
    }

    [Theory]
    [InlineData(1, new byte[] { 1, 2, 3, 4 })]
    [InlineData(3, new byte[] { 4, 3, 2, 1 })]
    [InlineData(6, new byte[] { 3, 1, 4, 2 })]
    [InlineData(8, new byte[] { 2, 4, 1, 3 })]
    public void A_preview_is_turned_upright(int orientation, byte[] expected) => Assert.Equal(expected, RawPhoto.Turn([1, 2, 3, 4], 2, orientation));

    private static byte[] Raw(byte[] preview, int sensorSeed)
    {
        var sensor = new byte[60_000];
        new Random(sensorSeed).NextBytes(sensor);
        const int entries = 7, data = 8 + 2 + entries * 12 + 4;
        var header = new byte[data];
        "II*\0"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), entries);
        (int Tag, int Value)[] tags = [(0x100, 200), (0x101, 150), (0x103, 1), (0x111, data), (0x117, sensor.Length), (0x201, data + sensor.Length), (0x202, preview.Length)];
        for (int i = 0; i < entries; i++)
        {
            var entry = header.AsSpan(10 + i * 12);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)tags[i].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], 4);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)tags[i].Value);
        }
        return [.. header, .. sensor, .. preview];
    }

    private static byte[] Heic(int picture, int preview)
    {
        byte[] Item(byte id, string type) => Box("infe", [2, 0, 0, 0, 0, id, 0, 0, .. System.Text.Encoding.ASCII.GetBytes(type), 0]);
        byte[] Place(byte id, int size) => [0, id, 0, 0, 0, 1, 0, 0, 0, 0, .. Number(size)];
        var items = Box("iinf", [0, 0, 0, 0, 0, 2, .. Item(1, "hvc1"), .. Item(2, "hvc1")]);
        var places = Box("iloc", [0, 0, 0, 0, 0x44, 0, 0, 2, .. Place(1, picture), .. Place(2, preview)]);
        var links = Box("iref", [0, 0, 0, 0, .. Box("thmb", [0, 2, 0, 1, 0, 1])]);
        return [.. Box("ftyp", [.. "heic"u8, 0, 0, 0, 0, .. "mif1"u8]), .. Box("meta", [0, 0, 0, 0, .. items, .. places, .. links]), .. Box("mdat", new byte[picture + preview])];
    }

    private static byte[] Box(string type, byte[] content) => [.. Number(content.Length + 8), .. System.Text.Encoding.ASCII.GetBytes(type), .. content];

    private static byte[] Number(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static async Task ConvertAsync(string from, string to)
    {
        var result = await FfmpegTools.Locate()!.RunFfmpegAsync(["-v", "error", "-i", from, "-frames:v", "1", "-q:v", "2", to], CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
    }

    private static Task<DuplicateReport> FindAsync(TempFolder temp) =>
        DuplicateFinder.FindAsync(new DuplicateOptions { Sources = [temp.Root], TargetRoot = temp.Root }, null, CancellationToken.None);
}
