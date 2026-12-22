using System.Collections.ObjectModel;
using MediaSorter.Core.Duplicates;

namespace MediaSorter.App;

public sealed record PickedDuplicate(DuplicateTile Tile, DuplicateMove Move);

public sealed class DeletePrompt(IReadOnlyList<PickedDuplicate> picked, DuplicateKind kind, ObservableCollection<DuplicateGroupView> groups)
{
    public IReadOnlyList<PickedDuplicate> Picked { get; } = picked;
    public DuplicateKind Kind { get; } = kind;
    public ObservableCollection<DuplicateGroupView> Groups { get; } = groups;
    public IReadOnlyList<string> Paths { get; } = picked.Select(p => p.Move.File.Path).ToList();

    private string Files => Picked.Count == 1 ? "1 file" : $"{Picked.Count:N0} files";
    public string Title => $"Delete {Files} permanently?";
    public string ConfirmLabel => $"Delete {Files}";
    public string Warning => $"This can't be undone. {(Picked.Count == 1 ? "It does" : "They do")} not go to the Recycle Bin or Trash, and Undo can't bring {(Picked.Count == 1 ? "it" : "them")} back.";
    public string Detail => $"Frees {DuplicateTile.FormatSize(Picked.Sum(p => p.Move.File.Size))}. " + Kind switch
    {
        DuplicateKind.Exact => "One identical copy of each stays. It is compared again right before each delete.",
        DuplicateKind.SamePixels => "The photo you keep of each set stays. Dates, locations and other details found only in the deleted files are lost.",
        _ => "The photo you keep of each set stays. These only look alike, so anything found only in the deleted photos is lost."
    };
}
