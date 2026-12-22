using MediaSorter.Core.Planning;

namespace MediaSorter.Core.Tests;

internal static class Samples
{
    public static SortOptions Sort(TempFolder temp, bool move = false) => new()
    {
        Sources = [temp.At("in")],
        TargetRoot = temp.At("out"),
        Move = move,
        VerifyPhotosByDecoding = false,
        DeepVerifyVideos = false
    };
}
