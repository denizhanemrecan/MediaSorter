using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.Planning;

public sealed record SortOptions
{
    public required IReadOnlyList<string> Sources { get; init; }
    public required string TargetRoot { get; init; }
    public string GalleryFolder { get; init; } = "Gallery";
    public string BrokenFolder { get; init; } = "Broken";
    public string OtherFolder { get; init; } = "Other";
    public string JunkFolder { get; init; } = "Junk";
    public string Template { get; init; } = LayoutTemplate.Default;
    public FileNaming? Naming { get; init; }
    public bool Move { get; init; }
    public bool FixExtensions { get; init; } = true;
    public bool SkipDuplicates { get; init; } = true;
    public bool IncludeUnknown { get; init; }
    public bool VerifyPhotosByDecoding { get; init; } = true;
    public bool DeepVerifyVideos { get; init; } = true;
    public int MaxParallelism { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    public bool DetectClutter { get; init; }
    public bool DetectBlur { get; init; } = true;
    public IReadOnlySet<ClutterKind> SetAside { get; init; } = new HashSet<ClutterKind>();
    public IReadOnlySet<string> KeepInGallery { get; init; } = new HashSet<string>();
    public string? FfmpegDirectory { get; init; }
}
