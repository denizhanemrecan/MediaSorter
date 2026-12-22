using System.Numerics.Tensors;
using System.Text;
using MediaSorter.Core.Analysis;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Semantic;

public sealed record IndexEntry(string RelativePath, long Size, long ModifiedTicks, float[] Vector);

public sealed record SearchHit(string Path, float Score);

public sealed record SimilarPair(string First, string Second, float Score);

public sealed record IndexUpdate(int Added, int Unchanged, int Removed, IReadOnlyList<SkippedFile> Skipped);

public sealed class EmbeddingIndex
{
    private const string Magic = "MSCLIP01";
    private const int BatchSize = 16;

    private readonly string _root;
    private readonly Dictionary<string, IndexEntry> _entries = new(PathRules.Comparer);

    private EmbeddingIndex(string root) => _root = root;

    public int Count => _entries.Count;
    public string FilePath => Path.Combine(_root, Planner.StateFolder, "clip-index.bin");

    public static EmbeddingIndex Load(string root)
    {
        var index = new EmbeddingIndex(Path.GetFullPath(root));
        if (!File.Exists(index.FilePath))
            return index;

        using var reader = new BinaryReader(File.OpenRead(index.FilePath), Encoding.UTF8);
        if (Encoding.ASCII.GetString(reader.ReadBytes(Magic.Length)) != Magic || reader.ReadInt32() != ClipEncoder.Dimension)
            return index;

        var count = reader.ReadInt32();
        for (var i = 0; i < count; i++)
        {
            var path = reader.ReadString();
            var size = reader.ReadInt64();
            var ticks = reader.ReadInt64();
            var vector = new float[ClipEncoder.Dimension];
            for (var d = 0; d < vector.Length; d++)
                vector[d] = reader.ReadSingle();
            index._entries[path] = new IndexEntry(path, size, ticks, vector);
        }
        return index;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        using (var writer = new BinaryWriter(File.Create(temp), Encoding.UTF8))
        {
            writer.Write(Encoding.ASCII.GetBytes(Magic));
            writer.Write(ClipEncoder.Dimension);
            writer.Write(_entries.Count);
            foreach (var e in _entries.Values)
            {
                writer.Write(e.RelativePath);
                writer.Write(e.Size);
                writer.Write(e.ModifiedTicks);
                foreach (var f in e.Vector)
                    writer.Write(f);
            }
        }
        File.Move(temp, FilePath, overwrite: true);
    }

    public async Task<IndexUpdate> UpdateAsync(ClipEncoder encoder, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var skipped = new List<SkippedFile>();
        var current = MediaFiles.Find([_root], SkipStep.Index, skipped, ct)
            .Select(f => (File: f, Info: new FileInfo(f.Path), Relative: Path.GetRelativePath(_root, f.Path)))
            .Where(f => f.Info.Exists)
            .ToList();

        var seen = new HashSet<string>(current.Select(c => c.Relative), PathRules.Comparer);
        var removed = _entries.Keys.Where(k => !seen.Contains(k) && !File.Exists(Path.Combine(_root, k))).ToList();
        foreach (var key in removed)
            _entries.Remove(key);

        var pending = current
            .Where(c => !_entries.TryGetValue(c.Relative, out var e) || e.Size != c.Info.Length || e.ModifiedTicks != c.Info.LastWriteTimeUtc.Ticks)
            .ToList();

        int added = 0;
        for (var start = 0; start < pending.Count; start += BatchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = pending.Skip(start).Take(BatchSize).ToList();
            var vectors = await EncodeAsync(encoder, batch.Select(b => b.File).ToList(), skipped, ct);
            for (var i = 0; i < batch.Count; i++)
            {
                if (vectors[i] is not { } v)
                    continue;
                _entries[batch[i].Relative] = new IndexEntry(batch[i].Relative, batch[i].Info.Length, batch[i].Info.LastWriteTimeUtc.Ticks, v);
                added++;
            }
            progress?.Report(new ProgressInfo("Indexing", Math.Min(start + BatchSize, pending.Count), pending.Count));
        }

        return new IndexUpdate(added, current.Count - pending.Count, removed.Count, skipped);
    }

    private static async Task<float[]?[]> EncodeAsync(ClipEncoder encoder, IReadOnlyList<MediaFile> files, List<SkippedFile> skipped, CancellationToken ct)
    {
        try
        {
            var vectors = await encoder.EncodeImagesAsync(files.Select(f => f.Path).ToList(), ct).ConfigureAwait(false);
            skipped.AddRange(files.Where((_, i) => vectors[i] is null).Select(f => new SkippedFile(f.Path, f.Type, SkipStep.Index, SkipReason.PictureUnreadable)));
            return vectors;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (files is [var file])
            {
                skipped.Add(SkippedFile.From(file.Path, SkipStep.Index, ex, file.Type));
                return [null];
            }
            var vectors = new List<float[]?>();
            foreach (var one in files)
                vectors.AddRange(await EncodeAsync(encoder, [one], skipped, ct).ConfigureAwait(false));
            return [.. vectors];
        }
    }

    public IReadOnlyList<SearchHit> Search(float[] query, int top) =>
        _entries.Values
            .Select(e => new SearchHit(e.RelativePath, TensorPrimitives.Dot(query, e.Vector)))
            .OrderByDescending(h => h.Score)
            .Take(top)
            .ToList();

    public IReadOnlyList<SearchHit> MoreLike(string relativePath, int top)
    {
        if (!_entries.TryGetValue(relativePath, out var anchor))
            throw new ArgumentException($"{relativePath} is not in the index.");
        return Search(anchor.Vector, top + 1).Where(h => !string.Equals(h.Path, anchor.RelativePath, PathRules.Comparison)).Take(top).ToList();
    }

    public IReadOnlyList<SimilarPair> NearDuplicates(float threshold, CancellationToken ct = default)
    {
        var items = _entries.Values.ToArray();
        var pairs = new System.Collections.Concurrent.ConcurrentBag<SimilarPair>();
        Parallel.For(0, items.Length, new ParallelOptions { CancellationToken = ct }, i =>
        {
            for (var j = i + 1; j < items.Length; j++)
            {
                var score = TensorPrimitives.Dot(items[i].Vector, items[j].Vector);
                if (score >= threshold)
                    pairs.Add(new SimilarPair(items[i].RelativePath, items[j].RelativePath, score));
            }
        });
        return pairs.OrderByDescending(p => p.Score).ToList();
    }
}
