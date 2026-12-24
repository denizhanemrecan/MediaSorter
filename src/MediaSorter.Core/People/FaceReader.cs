using System.Numerics;
using System.Numerics.Tensors;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.People;

public sealed class FaceReader : IFaceReader, IDisposable
{
    public const int PictureSide = 1600;
    public const string DetectorFile = "yunet.onnx";
    public const string RecognizerFile = "sface.onnx";
    private const string Folder = "faces";
    private const int SmallSide = 480;
    private const int FaceSide = 112;
    private const float SmallestFace = 36;

    private static readonly string[] OtherAppFolders = ["app", "."];
    private static readonly Vector2[] StandardLandmarks =
        [new(38.2946f, 51.6963f), new(73.5318f, 51.5014f), new(56.0252f, 71.7366f), new(41.5493f, 92.3655f), new(70.7299f, 92.2041f)];

    private readonly SessionOptions _options = new() { IntraOpNumThreads = 1, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
    private readonly InferenceSession _detection;
    private readonly InferenceSession _recognition;
    private readonly FaceDetector _detector;

    public FaceReader(string modelFolder)
    {
        _detection = new InferenceSession(Path.Combine(modelFolder, DetectorFile), _options);
        _recognition = new InferenceSession(Path.Combine(modelFolder, RecognizerFile), _options);
        _detector = new FaceDetector(_detection);
    }

    public static string? Locate()
    {
        var here = AppContext.BaseDirectory;
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(here)) ?? here;
        return OtherAppFolders.Select(f => Path.Combine(parent, f)).Prepend(here)
            .Select(f => Path.Combine(f, Folder))
            .FirstOrDefault(f => File.Exists(Path.Combine(f, DetectorFile)) && File.Exists(Path.Combine(f, RecognizerFile)));
    }

    public IReadOnlyList<SeenFace> Read(RgbPicture picture)
    {
        var small = picture.ShrunkTo(SmallSide);
        float growth = (float)picture.Width / small.Width;
        var spots = _detector.Find(small).Select(s => s.Scaled(growth));
        if (small != picture)
            spots = spots.Concat(_detector.Find(picture));
        return FaceDetector.WithoutOverlaps(spots)
            .Where(s => Math.Min(s.Width, s.Height) >= SmallestFace)
            .Select(s => new SeenFace(AreaOf(s, picture), Describe(s, picture, small, growth)))
            .ToList();
    }

    private static FaceArea AreaOf(FaceSpot spot, RgbPicture picture)
    {
        float left = Math.Clamp(spot.Left / picture.Width, 0, 1), top = Math.Clamp(spot.Top / picture.Height, 0, 1);
        return new FaceArea(left, top, Math.Clamp((spot.Left + spot.Width) / picture.Width, 0, 1) - left, Math.Clamp((spot.Top + spot.Height) / picture.Height, 0, 1) - top);
    }

    private byte[] Describe(FaceSpot spot, RgbPicture picture, RgbPicture small, float growth)
    {
        bool fitsSmall = spot.Width / growth >= FaceSide;
        var input = Straighten(fitsSmall ? small : picture, fitsSmall ? [.. spot.Landmarks.Select(l => l / growth)] : spot.Landmarks);
        using var output = _recognition.Run([NamedOnnxValue.CreateFromTensor(_recognition.InputNames[0], input)]);
        return FaceSignature.Pack(output[0].AsEnumerable<float>().ToArray());
    }

    private static DenseTensor<float> Straighten(RgbPicture picture, Vector2[] landmarks)
    {
        var (turn, shift) = TurnFromStandard(landmarks);
        const int plane = FaceSide * FaceSide;
        var data = new float[plane * RgbPicture.Channels];
        for (int y = 0; y < FaceSide; y++)
            for (int x = 0; x < FaceSide; x++)
            {
                float sourceX = turn.X * x - turn.Y * y + shift.X, sourceY = turn.Y * x + turn.X * y + shift.Y;
                for (int channel = 0; channel < RgbPicture.Channels; channel++)
                    data[channel * plane + y * FaceSide + x] = picture.Sample(sourceX, sourceY, channel);
            }
        return new DenseTensor<float>(data, [1, RgbPicture.Channels, FaceSide, FaceSide]);
    }

    private static (Vector2 Turn, Vector2 Shift) TurnFromStandard(Vector2[] landmarks)
    {
        var from = StandardLandmarks.Aggregate(Vector2.Add) / StandardLandmarks.Length;
        var to = landmarks.Aggregate(Vector2.Add) / landmarks.Length;
        float along = 0, across = 0, spread = 0;
        for (int i = 0; i < landmarks.Length; i++)
        {
            Vector2 a = StandardLandmarks[i] - from, b = landmarks[i] - to;
            along += Vector2.Dot(a, b);
            across += a.X * b.Y - a.Y * b.X;
            spread += a.LengthSquared();
        }
        var turn = new Vector2(along, across) / spread;
        return (turn, to - new Vector2(turn.X * from.X - turn.Y * from.Y, turn.Y * from.X + turn.X * from.Y));
    }

    public void Dispose()
    {
        _detection.Dispose();
        _recognition.Dispose();
        _options.Dispose();
    }
}
