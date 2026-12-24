using System.Text.Json.Serialization;

namespace MediaSorter.Core.Skips;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkipStep
{
    Check,
    DeepCheck,
    SetAside,
    Copy,
    Move,
    Rename,
    Undo,
    Delete,
    Compare,
    CompareLooks,
    Recover,
    Split,
    Extract,
    Index,
    Faces
}

public static class SkipSteps
{
    public static string Describe(this SkipStep step, string what) => step switch
    {
        SkipStep.DeepCheck => $"open {what} to look for damage",
        SkipStep.SetAside => $"look for blur or a screenshot in {what}",
        SkipStep.Copy => $"copy {what}",
        SkipStep.Move => $"move {what}",
        SkipStep.Rename => $"rename {what}",
        SkipStep.Undo => $"put back {what}",
        SkipStep.Delete => $"delete {what}",
        SkipStep.Compare => $"look for copies of {what}",
        SkipStep.CompareLooks => $"compare the look of {what}",
        SkipStep.Recover => $"recover {what}",
        SkipStep.Split => $"split {what}",
        SkipStep.Extract => $"pull photos out of {what}",
        SkipStep.Faces => $"look for faces in {what}",
        SkipStep.Index => $"make {what} searchable",
        _ => $"check {what}"
    };
}
