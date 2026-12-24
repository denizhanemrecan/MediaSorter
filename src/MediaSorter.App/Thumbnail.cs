using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaSorter.Core.People;
using MediaSorter.Core.Tools;

namespace MediaSorter.App;

public sealed class Thumbnail(Func<Task<Bitmap?>> load) : ObservableObject
{
    private Bitmap? _image;
    private bool _requested;

    public Thumbnail(string path, string format, int width, ThumbnailSource source) : this(() => source.LoadAsync(path, format, width))
    {
    }

    public Bitmap? Image
    {
        get
        {
            if (!_requested)
            {
                _requested = true;
                _ = LoadAsync();
            }
            return _image;
        }
    }

    private async Task LoadAsync()
    {
        _image = await load();
        OnPropertyChanged(nameof(Image));
    }
}

public sealed class ThumbnailSource(FfmpegTools? ffmpeg)
{
    private readonly SemaphoreSlim _decoders = new(4);

    public async Task<Bitmap?> LoadAsync(string path, string format, int width)
    {
        await _decoders.WaitAsync();
        try
        {
            return await Task.Run(() => Decode(path, width)) ?? await DecodeWithFfmpegAsync(path, format, width);
        }
        finally
        {
            _decoders.Release();
        }
    }

    public async Task<Bitmap?> LoadFaceAsync(KnownFile file, KnownFace face, int side)
    {
        if (ffmpeg is null)
            return null;
        await _decoders.WaitAsync();
        try
        {
            var png = await Task.Run(() => ffmpeg.RenderFaceAsync(file.Path, file.Type, face.Moment, face.Area, side, CancellationToken.None));
            return png is null ? null : Decode(() => new MemoryStream(png), side);
        }
        finally
        {
            _decoders.Release();
        }
    }

    private async Task<Bitmap?> DecodeWithFfmpegAsync(string path, string format, int width)
    {
        if (ffmpeg is null || !File.Exists(path))
            return null;
        var png = await Task.Run(() => ffmpeg.RenderPreviewAsync(path, format, width, CancellationToken.None));
        return png is null ? null : Decode(() => new MemoryStream(png), width);
    }

    private static Bitmap? Decode(string path, int width) =>
        Decode(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), width);

    private static Bitmap? Decode(Func<Stream> open, int width)
    {
        try
        {
            using var stream = open();
            return Bitmap.DecodeToWidth(stream, width);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
