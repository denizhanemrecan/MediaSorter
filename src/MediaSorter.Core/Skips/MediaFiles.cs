using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;

namespace MediaSorter.Core.Skips;

public sealed record MediaFile(string Path, FileType Type);

public static class MediaFiles
{
    public static IReadOnlyList<MediaFile> Find(IEnumerable<string> filesAndFolders, SkipStep step, ICollection<SkippedFile> skipped, CancellationToken ct)
    {
        var found = new List<MediaFile>();
        foreach (var path in filesAndFolders.Select(Path.GetFullPath))
        {
            if (!Directory.Exists(path))
            {
                Add(path, isChosen: true);
                continue;
            }
            foreach (var file in FolderReader.ReadTree([new DirectoryInfo(path)], skipped, e => e.Name != Planner.StateFolder, ct))
                Add(file.FullName, isChosen: false);
        }
        return found;

        void Add(string path, bool isChosen)
        {
            try
            {
                var type = FileTypeDetector.Detect(path);
                if (type.Kind != MediaKind.Unknown)
                    found.Add(new MediaFile(path, type));
                else if (isChosen || MediaNames.LooksLikeMedia(path))
                    skipped.Add(new SkippedFile(path, type, step, SkipReason.UnknownFormat));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(SkippedFile.From(path, step, ex));
            }
        }
    }
}
