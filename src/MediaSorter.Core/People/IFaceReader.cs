using MediaSorter.Core.Tools;

namespace MediaSorter.Core.People;

public sealed record SeenFace(FaceArea Area, byte[] Signature);

public interface IFaceReader
{
    IReadOnlyList<SeenFace> Read(RgbPicture picture);
}
