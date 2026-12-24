using System.Text.Json.Serialization;
using MediaSorter.Core.Analysis;

namespace MediaSorter.Core.People;

public sealed class KnownFace
{
    private float[]? _direction;

    public required FaceArea Area { get; init; }
    public required byte[] Signature { get; init; }
    public double? Moment { get; init; }
    public int? Person { get; set; }
    public HashSet<int> NotPeople { get; init; } = [];

    [JsonIgnore]
    internal float[] Direction => _direction ??= FaceSignature.Unpack(Signature);
}

public sealed class KnownFile
{
    public required string Path { get; set; }
    public required long Size { get; init; }
    public required long ModifiedTicks { get; set; }
    public required FileType Type { get; init; }
    public required string Content { get; init; }
    public required IReadOnlyList<KnownFace> Faces { get; init; }
}

public sealed record FaceInFile(KnownFile File, KnownFace Face);

public sealed record Person(int Id, string Name, IReadOnlyList<FaceInFile> Faces)
{
    public bool IsNamed => Name.Length > 0;
    public FaceInFile Cover => Faces.MaxBy(f => f.Face.Area.Size * (f.File.Type.Kind == MediaKind.Photo ? 2 : 1))!;
    public IReadOnlyList<KnownFile> Files { get; } = Faces.Select(f => f.File).Distinct().ToList();
}
