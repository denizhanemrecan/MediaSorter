using System.Security.Cryptography;

namespace MediaSorter.Core.Tools;

public static class VerifiedMove
{
    public const string PartialExtension = ".mediasorter-part";
    private const int BufferSize = 1 << 20;

    public static async Task MoveAsync(string source, string destination, CancellationToken ct, string? stagingDirectory = null)
    {
        if (Volume.IsShared(source, destination))
        {
            await Task.Run(() => File.Move(source, destination, overwrite: false), ct).ConfigureAwait(false);
            return;
        }

        await CopyAsync(source, destination, ct, stagingDirectory).ConfigureAwait(false);
        try
        {
            var attributes = File.GetAttributes(source);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(source, attributes & ~FileAttributes.ReadOnly);
            File.Delete(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(destination);
            throw;
        }
    }

    public static async Task<string> CopyAsync(string source, string destination, CancellationToken ct, string? stagingDirectory = null)
    {
        var staging = stagingDirectory ?? Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(staging);
        var partial = Path.Combine(staging, $".{Guid.NewGuid():N}{PartialExtension}");
        try
        {
            byte[] written;
            await using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                written = await CopyAndHashAsync(src, partial, ct).ConfigureAwait(false);
                await using (var copy = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var readBack = await SHA256.HashDataAsync(copy, ct).ConfigureAwait(false);
                    if (!written.AsSpan().SequenceEqual(readBack))
                        throw new IOException("the copy does not match the original; the original was kept");
                }
                File.SetCreationTimeUtc(partial, File.GetCreationTimeUtc(source));
                File.SetLastWriteTimeUtc(partial, File.GetLastWriteTimeUtc(source));
            }
            File.Move(partial, destination, overwrite: false);
            return Convert.ToHexString(written);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    private static async Task<byte[]> CopyAndHashAsync(FileStream source, string partial, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        target.Flush(flushToDisk: true);
        return hash.GetHashAndReset();
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
