using System.Security.Cryptography;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Import;

internal sealed class ArchiveIndex
{
    private const string FileName = "archive-index.json";

    private sealed record HashedFile(long Size, DateTime ModifiedUtc, string Hash);

    private readonly string _targetRoot;
    private readonly Dictionary<long, List<FileInfo>> _bySize = [];
    private readonly Dictionary<string, HashedFile> _hashes = new(PathRules.Comparer);
    private bool _changed;

    private ArchiveIndex(string targetRoot) => _targetRoot = targetRoot;

    private string IndexPath => Path.Combine(_targetRoot, Planner.StateFolder, FileName);

    public static ArchiveIndex Load(SortOptions options, CancellationToken ct)
    {
        var index = new ArchiveIndex(Path.GetFullPath(options.TargetRoot));
        var remembered = JsonFile.Read<Dictionary<string, HashedFile>>(index.IndexPath) ?? [];
        var enumeration = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var folder in Planner.ArchiveFolders(options).Select(f => new DirectoryInfo(Path.Combine(index._targetRoot, f))).Where(f => f.Exists))
        {
            foreach (var file in folder.EnumerateFiles("*", enumeration))
            {
                ct.ThrowIfCancellationRequested();
                index.Add(file);
                var key = index.KeyOf(file.FullName);
                if (remembered.TryGetValue(key, out var known) && known.Size == file.Length && known.ModifiedUtc == file.LastWriteTimeUtc)
                    index._hashes[key] = known;
            }
        }
        index._changed = index._hashes.Count != remembered.Count;
        return index;
    }

    public bool HasSize(long size) => _bySize.ContainsKey(size);

    public async Task<bool> ContainsAsync(long size, string hash, CancellationToken ct)
    {
        foreach (var file in _bySize.GetValueOrDefault(size) ?? [])
            if (await HashOfAsync(file, ct).ConfigureAwait(false) == hash)
                return true;
        return false;
    }

    public void Remember(string path, string hash)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
            return;
        _hashes[KeyOf(path)] = new HashedFile(file.Length, file.LastWriteTimeUtc, hash);
        _changed = true;
    }

    public void Save()
    {
        if (!_changed)
            return;
        JsonFile.Write(IndexPath, _hashes);
        _changed = false;
    }

    public static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
    }

    private async Task<string?> HashOfAsync(FileInfo file, CancellationToken ct)
    {
        if (_hashes.TryGetValue(KeyOf(file.FullName), out var known))
            return known.Hash;
        try
        {
            var hash = await HashAsync(file.FullName, ct).ConfigureAwait(false);
            Remember(file.FullName, hash);
            return hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Add(FileInfo file)
    {
        if (!_bySize.TryGetValue(file.Length, out var bucket))
            _bySize[file.Length] = bucket = [];
        bucket.Add(file);
    }

    private string KeyOf(string path) => Path.GetRelativePath(_targetRoot, path);
}
