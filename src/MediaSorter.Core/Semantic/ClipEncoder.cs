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

        var pixels = await PreprocessBatchAsync(paths, ct).ConfigureAwait(false);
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

    // Formats whose single video stream is the picture; HEIC grids and multi-frame files go through the per-file path.
    private static readonly HashSet<string> BatchableExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };

    private async Task<float[]?[]> PreprocessBatchAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        var pixels = new float[]?[paths.Count];
        var batchable = Enumerable.Range(0, paths.Count).Where(i => BatchableExtensions.Contains(Path.GetExtension(paths[i]))).ToList();
        var decodedTogether = batchable.Count > 1 && await DecodeTogetherAsync(batchable.Select(i => paths[i]).ToList(), batchable, pixels, ct).ConfigureAwait(false);

        var remaining = Enumerable.Range(0, paths.Count).Where(i => !decodedTogether || !batchable.Contains(i)).ToList();
        var single = await Task.WhenAll(remaining.Select(i => PreprocessAsync(paths[i], ct))).ConfigureAwait(false);
        for (var r = 0; r < remaining.Count; r++)
            pixels[remaining[r]] = single[r];
        return pixels;
    }

    // One ffmpeg process for the whole batch: process start-up dominates on machines where every launch is slow
    // (reputation checks, EDR hooks). Any failure falls back to one process per file, so a bad file costs one retry.
    private async Task<bool> DecodeTogetherAsync(IReadOnlyList<string> files, IReadOnlyList<int> slots, float[]?[] pixels, CancellationToken ct)
    {
        var args = new List<string> { "-v", "error" };
        foreach (var file in files)
            args.AddRange(["-i", file]);

        var graph = new System.Text.StringBuilder();
        for (var i = 0; i < files.Count; i++)
            graph.Append($"[{i}:v:0]trim=end_frame=1,setpts=PTS-STARTPTS,scale={InputSize}:{InputSize}:force_original_aspect_ratio=increase:flags=bicubic,crop={InputSize}:{InputSize},setsar=1,format=rgb24[v{i}];");
        for (var i = 0; i < files.Count; i++)
            graph.Append($"[v{i}]");
        graph.Append($"concat=n={files.Count}:v=1:a=0[out]");

        // passthrough: the default constant-frame-rate muxing drops most of the single-frame segments.
        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[out]", "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1"]);
        var result = await _ffmpeg.RunFfmpegAsync(args, ct, binaryStdout: true).ConfigureAwait(false);

        const int frameBytes = InputSize * InputSize * 3;
        if (result.ExitCode != 0 || result.StdOutBytes is not { } rgb || rgb.Length != files.Count * frameBytes)
            return false;

        for (var i = 0; i < files.Count; i++)
            pixels[slots[i]] = ToNormalizedPlanes(rgb.AsSpan(i * frameBytes, frameBytes));
        return true;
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

        if (result.ExitCode != 0 || result.StdOutBytes is not { Length: InputSize * InputSize * 3 } rgb)
            return null;
        return ToNormalizedPlanes(rgb);
    }

    private static float[] ToNormalizedPlanes(ReadOnlySpan<byte> rgb)
    {
        const int plane = InputSize * InputSize;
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
