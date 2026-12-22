using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Recovery;

public sealed record SplitResult(string Media, string Remainder);

public static class ConcatenationSplitter
{
    private const int CopyBufferBytes = 1 << 20;
    private const string UnknownExtension = ".bin";

    public static async Task<SplitResult> SplitAsync(MediaInfo media, string outputDirectory, CancellationToken ct)
    {
        if (media.Health.MediaEnd is not { } mediaEnd || mediaEnd <= 0 || mediaEnd >= media.Size)
            throw new ArgumentException("file is not a split candidate", nameof(media));

        Directory.CreateDirectory(outputDirectory);
        var stem = Path.GetFileNameWithoutExtension(media.Path).Trim();
        var head = FreePath.For(Path.Combine(outputDirectory, stem + media.Type.Extension));
        var tail = FreePath.For(Path.Combine(outputDirectory, stem + "_remainder" + UnknownExtension));

        await using (var source = new FileStream(media.Path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await CopyRangeAsync(source, head, mediaEnd, ct).ConfigureAwait(false);
            await CopyRangeAsync(source, tail, media.Size - mediaEnd, ct).ConfigureAwait(false);
        }

        var tailType = FileTypeDetector.Detect(tail);
        if (tailType.Kind != MediaKind.Unknown)
        {
            var named = FreePath.For(Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(tail) + tailType.Extension));
            File.Move(tail, named);
            tail = named;
        }
        var timestamp = File.GetLastWriteTime(media.Path);
        File.SetLastWriteTime(head, timestamp);
        File.SetLastWriteTime(tail, timestamp);
        return new SplitResult(head, tail);
    }

    private static async Task CopyRangeAsync(Stream source, string destination, long count, CancellationToken ct)
    {
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferBytes, FileOptions.Asynchronous);
        var buffer = new byte[CopyBufferBytes];
        while (count > 0)
        {
            int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count)), ct).ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException();
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            count -= read;
        }
    }
}
