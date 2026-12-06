using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MediaSorter.Core.Semantic;

public sealed partial class ClipTokenizer
{
    public const int ContextLength = 77;
    private const string StartToken = "<|startoftext|>";
    private const string EndToken = "<|endoftext|>";

    private readonly Dictionary<string, long> _vocab;
    private readonly Dictionary<(string, string), int> _ranks = [];
    private readonly Dictionary<string, string[]> _cache = [];
    private static readonly char[] ByteToChar = BuildByteMap();

    public ClipTokenizer(string vocabPath, string mergesPath)
    {
        _vocab = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(vocabPath))
                 ?? throw new InvalidDataException("Empty CLIP vocabulary.");
        var rank = 0;
        foreach (var line in File.ReadLines(mergesPath))
        {
            if (line.StartsWith("#version", StringComparison.Ordinal) || line.Length == 0)
                continue;
            var parts = line.Split(' ');
            if (parts.Length == 2)
                _ranks[(parts[0], parts[1])] = rank++;
        }
    }

    public long[] Encode(string text)
    {
        var ids = new List<long> { _vocab[StartToken] };
        var cleaned = WhitespaceRegex().Replace(text.Trim(), " ").ToLowerInvariant();
        foreach (Match match in TokenRegex().Matches(cleaned))
        {
            var mapped = new StringBuilder();
            foreach (var b in Encoding.UTF8.GetBytes(match.Value))
                mapped.Append(ByteToChar[b]);
            foreach (var piece in Bpe(mapped.ToString()))
                if (_vocab.TryGetValue(piece, out var id))
                    ids.Add(id);
            if (ids.Count >= ContextLength - 1)
                break;
        }
        if (ids.Count > ContextLength - 1)
            ids.RemoveRange(ContextLength - 1, ids.Count - (ContextLength - 1));
        ids.Add(_vocab[EndToken]);
        return [.. ids];
    }

    private string[] Bpe(string token)
    {
        if (_cache.TryGetValue(token, out var cached))
            return cached;

        var word = token.Select(c => c.ToString()).ToList();
        word[^1] += "</w>";

        while (word.Count > 1)
        {
            var best = -1;
            var bestRank = int.MaxValue;
            for (var i = 0; i < word.Count - 1; i++)
            {
                if (_ranks.TryGetValue((word[i], word[i + 1]), out var r) && r < bestRank)
                {
                    bestRank = r;
                    best = i;
                }
            }
            if (best < 0)
                break;

            var (first, second) = (word[best], word[best + 1]);
            var merged = new List<string>(word.Count);
            for (var i = 0; i < word.Count; i++)
            {
                if (i < word.Count - 1 && word[i] == first && word[i + 1] == second)
                {
                    merged.Add(first + second);
                    i++;
                }
                else
                {
                    merged.Add(word[i]);
                }
            }
            word = merged;
        }

        var result = word.ToArray();
        _cache[token] = result;
        return result;
    }

    // GPT-2 style reversible byte-to-unicode table, which CLIP's BPE vocabulary is keyed on.
    private static char[] BuildByteMap()
    {
        var map = new char[256];
        var printable = new List<int>();
        for (var b = '!'; b <= '~'; b++) printable.Add(b);
        for (var b = '¡'; b <= '¬'; b++) printable.Add(b);
        for (var b = '®'; b <= 'ÿ'; b++) printable.Add(b);

        var extra = 0;
        for (var b = 0; b < 256; b++)
            map[b] = printable.Contains(b) ? (char)b : (char)(256 + extra++);
        return map;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"<\|startoftext\|>|<\|endoftext\|>|'s|'t|'re|'ve|'m|'ll|'d|\p{L}+|\p{N}|[^\s\p{L}\p{N}]+", RegexOptions.IgnoreCase)]
    private static partial Regex TokenRegex();
}
