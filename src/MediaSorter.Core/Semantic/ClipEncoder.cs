using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Semantic;

public sealed class ClipEncoder : IDisposable
{
    public const int Dimension = 512;
    private const int InputSize = 224;
    private static readonly float[] Mean = [0.48145466f, 0.4578275f, 0.40821073f];
    private static readonly float[] Std = [0.26862954f, 0.26130258f, 0.27577711f];

    private readonly string _modelDirectory;
    private readonly FfmpegTools _ffmpeg;
    private readonly SessionOptions _options;
    private InferenceSession? _vision;
    private InferenceSession? _text;
    private ClipTokenizer? _tokenizer;

    public ClipEncoder(string modelDirectory, FfmpegTools ffmpeg)
    {
        _ffmpeg = ffmpeg;
        foreach (var file in RequiredFiles)
            if (!File.Exists(Path.Combine(modelDirectory, file)))
                throw new FileNotFoundException($"CLIP model file missing: {file}. Run tools/download-models.ps1.", Path.Combine(modelDirectory, file));

        _modelDirectory = modelDirectory;
        _options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
    }

    public static readonly string[] RequiredFiles = ["vision_model_quantized.onnx", "text_model_quantized.onnx", "vocab.json", "merges.txt"];

    public static string? Locate(string? explicitDirectory = null)
    {
        if (explicitDirectory is not null)
            return explicitDirectory;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "models", "clip");
            if (File.Exists(Path.Combine(candidate, RequiredFiles[0])))
                return candidate;
        }
        return null;
    }

    public float[] EncodeText(string text)
    {
        _text ??= new InferenceSession(Path.Combine(_modelDirectory, "text_model_quantized.onnx"), _options);
        _tokenizer ??= new ClipTokenizer(Path.Combine(_modelDirectory, "vocab.json"), Path.Combine(_modelDirectory, "merges.txt"));

        var ids = _tokenizer.Encode(text);
        var input = new DenseTensor<long>(ids, [1, ids.Length]);
        using var output = _text.Run([NamedOnnxValue.CreateFromTensor("input_ids", input)]);
        return Normalize(output.First(o => o.Name == "text_embeds").AsEnumerable<float>().ToArray());
    }

    /// <summary>Encodes a batch of images; entries that cannot be decoded come back null.</summary>
    public async Task<float[]?[]> EncodeImagesAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        _vision ??= new InferenceSession(Path.Combine(_modelDirectory, "vision_model_quantized.onnx"), _options);

        var pixels = await Task.WhenAll(paths.Select(p => PreprocessAsync(p, ct)));
        var results = new float[]?[paths.Count];
        var valid = Enumerable.Range(0, paths.Count).Where(i => pixels[i] is not null).ToList();
        if (valid.Count == 0)
            return results;

        const int plane = InputSize * InputSize * 3;
        var batch = new float[valid.Count * plane];
        for (var b = 0; b < valid.Count; b++)
            pixels[valid[b]]!.CopyTo(batch, b * plane);

        var tensor = new DenseTensor<float>(batch, [valid.Count, 3, InputSize, InputSize]);
        using var output = _vision.Run([NamedOnnxValue.CreateFromTensor("pixel_values", tensor)]);
        var embeds = output.First(o => o.Name == "image_embeds").AsTensor<float>();

        for (var b = 0; b < valid.Count; b++)
        {
            var vector = new float[Dimension];
            for (var d = 0; d < Dimension; d++)
                vector[d] = embeds[b, d];
            results[valid[b]] = Normalize(vector);
        }
        return results;
    }

    // ffmpeg does the decode (JPEG, PNG, HEIC, WebP...) and CLIP's resize-shortest-side + center-crop,
    // so untrusted files never reach an in-process image parser.
    private async Task<float[]?> PreprocessAsync(string path, CancellationToken ct)
    {
        var result = await _ffmpeg.RunFfmpegAsync(
        [
            "-v", "error", "-i", path, "-frames:v", "1",
            "-vf", $"scale={InputSize}:{InputSize}:force_original_aspect_ratio=increase:flags=bicubic,crop={InputSize}:{InputSize}",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1"
        ], ct, binaryStdout: true);

        const int plane = InputSize * InputSize;
        if (result.ExitCode != 0 || result.StdOutBytes is not { Length: plane * 3 } rgb)
            return null;

        var data = new float[3 * plane];
        for (var i = 0; i < plane; i++)
        {
            data[i] = (rgb[i * 3] / 255f - Mean[0]) / Std[0];
            data[plane + i] = (rgb[i * 3 + 1] / 255f - Mean[1]) / Std[1];
            data[2 * plane + i] = (rgb[i * 3 + 2] / 255f - Mean[2]) / Std[2];
        }
        return data;
    }

    private static float[] Normalize(float[] v)
    {
        var norm = MathF.Sqrt(System.Numerics.Tensors.TensorPrimitives.SumOfSquares(v));
        if (norm > 0)
            System.Numerics.Tensors.TensorPrimitives.Divide(v, norm, v);
        return v;
    }

    public void Dispose()
    {
        _vision?.Dispose();
        _text?.Dispose();
        _options.Dispose();
    }
}
