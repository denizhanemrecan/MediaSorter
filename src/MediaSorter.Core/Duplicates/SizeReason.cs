using System.Globalization;

namespace MediaSorter.Core.Duplicates;

public sealed record SizeReason(string Summary, string Details)
{
    private const double SameSizeTolerance = 0.02;
    private const double SamePixelsTolerance = 1.02;
    private const double SameCompressionTolerance = 1.1;

    public static SizeReason Explain(DuplicateFile file, DuplicateFile kept, DuplicateKind kind)
    {
        long difference = file.Size - kept.Size;
        var notes = file.Video is not null && kept.Video is not null ? VideoSizeReason.DescribeDifferences(file, kept) : "";
        var details = $"This file: {Describe(file)}\nKept one: {Describe(kept)}";
        if (Math.Abs(difference) <= SameSizeTolerance * Math.Max(file.Size, kept.Size))
            return new($"About the same size as the kept one{notes}", details);

        bool larger = difference > 0;
        var cause = FindCause(file, kept, kind, larger);
        if (kind == DuplicateKind.Similar && larger && !file.WasSavedFrom(kept))
            details += "\nA larger file is not always the better one: saving again at a higher quality adds size, not detail.";
        return new($"{FormatSize(Math.Abs(difference))} {(larger ? "larger" : "smaller")}: {cause}{notes}", details);
    }

    public static string DescribeKept(DuplicateFile kept) => kept.Video is not null ? VideoSizeReason.DescribeKept(kept) : string.Join(", ", new[] { kept.Type.Format, DescribeQuality(kept) }.Where(s => s.Length > 0));

    private static string FindCause(DuplicateFile file, DuplicateFile kept, DuplicateKind kind, bool larger)
    {
        if (file.Video is not null && kept.Video is not null)
            return VideoSizeReason.FindCause(file, kept, kind, larger);
        if (file.Makeup is { } one && kept.Makeup is { } other && one.Pages != other.Pages)
            return $"holds {one.Pages} pages, the kept one {other.Pages}, and only the first page was compared";
        if (file.Makeup is { } a && kept.Makeup is { } b)
        {
            int sign = larger ? 1 : -1;
            long picture = sign * (a.PictureBytes - b.PictureBytes), info = sign * (a.InfoBytes - b.InfoBytes), extra = sign * (a.ExtraBytes - b.ExtraBytes);
            if (extra > picture && extra >= info)
                return $"{(larger ? "it" : "the kept one")} also holds {Describe((larger ? a : b).Extra)}, the picture is not the reason";
            if (info > picture)
                return $"{(larger ? "more" : "less")} data about the photo (camera details, preview, color profile), the picture is not the reason";
        }
        return FindPictureCause(file, kept, kind, larger);
    }

    private static string FindPictureCause(DuplicateFile file, DuplicateFile kept, DuplicateKind kind, bool larger)
    {
        if (RawPhoto.IsRaw(file.Type) != RawPhoto.IsRaw(kept.Type))
            return RawPhoto.IsRaw(file.Type)
                ? $"RAW instead of {kept.Type.Format}, which holds the full sensor data"
                : $"{file.Type.Format} instead of RAW, a finished picture without the full sensor data";
        bool sameFormat = file.Type.Format == kept.Type.Format;
        if (kind == DuplicateKind.SamePixels)
            return $"{(sameFormat ? "packed differently" : $"{file.Type.Format} instead of {kept.Type.Format}")}, the picture is exactly the same";

        double pixels = (double)file.Width * file.Height, keptPixels = (double)kept.Width * kept.Height;
        if (larger && pixels > keptPixels * SamePixelsTolerance)
            return $"more pixels ({Resolution(file)} instead of {Resolution(kept)}){(file.Origin == PhotoOrigin.Upscaled ? ", but upscaling adds no real detail" : "")}";
        if (!larger && keptPixels > pixels * SamePixelsTolerance)
            return $"fewer pixels ({Resolution(file)} instead of {Resolution(kept)})";
        if (larger && file.WasSavedFrom(kept))
            return "saved again from a more compressed copy, so the extra size adds no detail";
        if (!larger && kept.WasSavedFrom(file))
            return "compressed more, but the kept one was saved again from such a copy and has no extra detail";
        if (file.Type.Format == "JPEG" && kept.Type.Format == "PNG" && !larger)
            return "JPEG instead of PNG, which saves space by dropping fine detail";
        if (file.Type.Format == "PNG" && kept.Type.Format == "JPEG" && larger)
            return "PNG instead of JPEG, which stores every pixel but can't bring back lost detail";
        if (!sameFormat)
            return $"{file.Type.Format} instead of {kept.Type.Format}, which packs pictures differently";
        if (file.Makeup?.Jpeg is not { } jpeg || kept.Makeup?.Jpeg is not { } keptJpeg)
            return "saved with other settings or edited";

        var (coarse, fine) = larger ? (keptJpeg, jpeg) : (jpeg, keptJpeg);
        if (larger && file.Origin == PhotoOrigin.Edited && kept.Origin == PhotoOrigin.Camera && coarse.Coarseness > fine.Coarseness * SameCompressionTolerance)
            return $"edited and saved again at a higher quality (about {jpeg.Quality}, the kept one about {keptJpeg.Quality}), which adds size, not real detail";
        if (coarse.Coarseness > fine.Coarseness * SameCompressionTolerance)
            return larger
                ? $"compressed less (quality about {jpeg.Quality}, the kept one about {keptJpeg.Quality})"
                : $"compressed more (quality about {jpeg.Quality}, the kept one about {keptJpeg.Quality}), which costs fine detail";
        if (fine.Coarseness > coarse.Coarseness * SameCompressionTolerance)
            return "the picture was edited or packed differently";
        return jpeg.ColorDetail != keptJpeg.ColorDetail
            ? $"stores color differently ({jpeg.ColorDetail}, the kept one {keptJpeg.ColorDetail})"
            : "same compression, so the picture was edited a little or packed differently";
    }

    private static string Describe(DuplicateFile file)
    {
        if (file.Video is not null)
            return $"{VideoSizeReason.Describe(file)}, {FormatSize(file.Size)}";
        var parts = new List<string> { DescribeKept(file), Resolution(file), FormatSize(file.Size) };
        if (file.Makeup is { } makeup)
        {
            parts.Add($"picture {FormatSize(makeup.PictureBytes)}");
            parts.Add($"data about the photo {FormatSize(makeup.InfoBytes)}");
            if (makeup.ExtraBytes > 0)
                parts.Add($"{Describe(makeup.Extra)} {FormatSize(makeup.ExtraBytes)}");
        }
        return string.Join(", ", parts);
    }

    private static string DescribeQuality(DuplicateFile file) => file.Makeup?.Jpeg is { } jpeg ? $"quality about {jpeg.Quality}" : "";

    private static string Describe(EmbeddedExtra extra) => extra switch
    {
        EmbeddedExtra.Video => "a short video",
        EmbeddedExtra.Picture => "a second picture (HDR layer or preview)",
        EmbeddedExtra.Padding => "empty filler",
        _ => "extra data after the picture"
    };

    private static string Resolution(DuplicateFile file) => $"{file.Width}×{file.Height}";

    private static string FormatSize(long bytes) => bytes >= 1L << 20
        ? string.Create(CultureInfo.CurrentCulture, $"{bytes / (double)(1L << 20):N1} MB")
        : string.Create(CultureInfo.CurrentCulture, $"{bytes / 1024.0:N0} KB");
}
