using CommunityToolkit.Mvvm.ComponentModel;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;

namespace MediaSorter.App;

public sealed partial class PlanRow(PlanItem item, string targetRoot, ThumbnailSource thumbnails) : ObservableObject
{
    private const int PreviewWidth = 360;

    public PlanItem Item { get; private set; } = item;
    public bool IsKept { get; set; }
    public ClutterKind Clutter => Item.Media.Clutter;
    public string? KeepLabel => Item.Category == PlanCategory.SetAside ? "Keep in Gallery" : IsKept ? "Set aside again" : null;

    public void Update(PlanItem item, bool isKept)
    {
        if (Item == item && IsKept == isKept)
            return;
        Item = item;
        IsKept = isKept;
        OnPropertyChanged(string.Empty);
    }

    public string FileName => Path.GetFileName(Item.SourcePath);
    public string SourcePath => Item.SourcePath;
    public string? NewName => Path.GetFileName(Item.Destination);
    public bool KeepsNameWithoutDate => Item.IsActionable && Item.Category == PlanCategory.Gallery && !Item.Media.Date.IsCaptureDate;
    public Thumbnail? Preview => Item.Media.Type.Kind == MediaKind.Unknown ? null : new Thumbnail(SourcePath, Format, PreviewWidth, thumbnails);
    public string Format => Item.Media.Type.Kind == MediaKind.Unknown ? "?" : Item.Media.Type.Format;
    public string Kind => Item.Media.Type.Kind.ToString();
    public string Date => Item.Media.Date.Value == DateTime.MinValue ? "" : Item.Media.Date.Value.ToString("yyyy-MM-dd HH:mm");
    public string DateSource => Item.Media.Date.Source switch
    {
        Core.Analysis.DateSource.Metadata => "metadata",
        Core.Analysis.DateSource.FileName => "file name",
        _ => Item.Media.Date.Detail
    };
    public string Action => Item.Action switch
    {
        PlanAction.Copy => "copy",
        PlanAction.Move => "move",
        PlanAction.SkipDuplicate => "duplicate",
        PlanAction.SkipUnknown => "skip",
        PlanAction.SkipJunk => "junk",
        _ => "error"
    };
    public string Category => Item.Category.ToString();
    public string Destination => Item.Destination is null ? "" : Path.GetRelativePath(targetRoot, Item.Destination);
    public string Note => Item.Note;
    public string Limits => Item.Media.Type.Describe();
    public bool IsBroken => Item.Category == PlanCategory.Broken;
    public Defect Defect => Item.Media.Defect;
    public string Problem => Defect.Describe();
    public bool IsRecoverable => Defect == Defect.Corrupt && Item.Media.Type.Kind is MediaKind.Video or MediaKind.Photo;
    public bool IsVideo => Item.Media.Type.Kind == MediaKind.Video;

    public string Status => Defect != Defect.None ? Problem : Item.Action switch
    {
        PlanAction.SkipDuplicate => "duplicate",
        PlanAction.SkipUnknown => "unknown",
        PlanAction.SkipJunk => "junk",
        PlanAction.SkipError => "error",
        _ when Item.Category == PlanCategory.SetAside => Clutter.Describe(),
        _ => IsBroken ? "broken" : "ok"
    };

    public string Tone => Defect switch
    {
        Defect.WrongExtension => "info",
        Defect.Concatenated => "warn",
        Defect.HiddenJpeg => "purple",
        Defect.Filled or Defect.Noise => "muted",
        Defect.Corrupt => "danger",
        _ when IsBroken || Item.Action == PlanAction.SkipError => "danger",
        _ when !Item.IsActionable => "muted",
        _ when Item.Category == PlanCategory.SetAside => "apart",
        _ => "ok"
    };

    public bool IsDangerTone => Tone == "danger";
    public bool IsWarnTone => Tone == "warn";
    public bool IsInfoTone => Tone is "info" or "apart";
    public bool IsPurpleTone => Tone == "purple";
    public bool IsMutedTone => Tone == "muted";

    public bool Contains(string text) =>
        FileName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        Destination.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        Note.Contains(text, StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    private string _recovery = "";
}
