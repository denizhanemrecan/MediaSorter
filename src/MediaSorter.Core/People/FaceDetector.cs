using System.Numerics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.People;

internal sealed record FaceSpot(float Left, float Top, float Width, float Height, float Score, Vector2[] Landmarks)
{
    public FaceSpot Scaled(float factor) =>
        new(Left * factor, Top * factor, Width * factor, Height * factor, Score, [.. Landmarks.Select(l => l * factor)]);

    public float Overlap(FaceSpot other)
    {
        float width = Math.Min(Left + Width, other.Left + other.Width) - Math.Max(Left, other.Left);
        float height = Math.Min(Top + Height, other.Top + other.Height) - Math.Max(Top, other.Top);
        if (width <= 0 || height <= 0)
            return 0;
        float shared = width * height;
        return shared / (Width * Height + other.Width * other.Height - shared);
    }
}

internal sealed class FaceDetector(InferenceSession session)
{
    private const int Landmarks = 5;
    private const int SizeStep = 32;
    private const float LeastScore = 0.8f;
    private const float MostOverlap = 0.3f;
    private static readonly int[] Strides = [8, 16, 32];

    public static IReadOnlyList<FaceSpot> WithoutOverlaps(IEnumerable<FaceSpot> spots)
    {
        var kept = new List<FaceSpot>();
        foreach (var spot in spots.OrderByDescending(s => s.Score))
            if (kept.TrueForAll(k => k.Overlap(spot) < MostOverlap))
                kept.Add(spot);
        return kept;
    }

    public IEnumerable<FaceSpot> Find(RgbPicture picture)
    {
        int width = RoundUp(picture.Width), height = RoundUp(picture.Height);
        using var output = session.Run([NamedOnnxValue.CreateFromTensor(session.InputNames[0], ToTensor(picture, width, height))]);
        var values = output.ToDictionary(o => o.Name, o => o.AsEnumerable<float>().ToArray());
        return Strides.SelectMany(stride => Decode(values, stride, width / stride)).ToList();
    }

    private static IEnumerable<FaceSpot> Decode(Dictionary<string, float[]> values, int stride, int columns)
    {
        float[] faceness = values[$"cls_{stride}"], presence = values[$"obj_{stride}"], boxes = values[$"bbox_{stride}"], points = values[$"kps_{stride}"];
        for (int cell = 0; cell < faceness.Length; cell++)
        {
            float score = MathF.Sqrt(Math.Clamp(faceness[cell], 0, 1) * Math.Clamp(presence[cell], 0, 1));
            if (score < LeastScore)
                continue;
            int column = cell % columns, row = cell / columns;
            float centerX = (column + boxes[cell * 4]) * stride, centerY = (row + boxes[cell * 4 + 1]) * stride;
            float width = MathF.Exp(boxes[cell * 4 + 2]) * stride, height = MathF.Exp(boxes[cell * 4 + 3]) * stride;
            var landmarks = new Vector2[Landmarks];
            for (int i = 0; i < Landmarks; i++)
                landmarks[i] = new Vector2(points[(cell * Landmarks + i) * 2] + column, points[(cell * Landmarks + i) * 2 + 1] + row) * stride;
            yield return new FaceSpot(centerX - width / 2, centerY - height / 2, width, height, score, landmarks);
        }
    }

    private static DenseTensor<float> ToTensor(RgbPicture picture, int width, int height)
    {
        int plane = width * height;
        var data = new float[plane * RgbPicture.Channels];
        for (int y = 0; y < picture.Height; y++)
            for (int x = 0; x < picture.Width; x++)
                for (int channel = 0; channel < RgbPicture.Channels; channel++)
                    data[(RgbPicture.Channels - 1 - channel) * plane + y * width + x] = picture.Pixels[(y * picture.Width + x) * RgbPicture.Channels + channel];
        return new DenseTensor<float>(data, [1, RgbPicture.Channels, height, width]);
    }

    private static int RoundUp(int size) => (size + SizeStep - 1) / SizeStep * SizeStep;
}
