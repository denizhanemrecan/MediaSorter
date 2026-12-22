namespace MediaSorter.Core.Duplicates;

public sealed record OriginalVerdict(DuplicateFile? Original, string Reason)
{
    private const double SameSizeTolerance = 1.02;

    public bool IsStrong => Original is not null;

    public static OriginalVerdict Judge(IReadOnlyList<DuplicateFile> lookAlikes)
    {
        var raws = lookAlikes.Where(f => RawPhoto.IsRaw(f.Type)).ToList();
        if (raws is [{ IsDamaged: false, Origin: PhotoOrigin.Camera or PhotoOrigin.PartialCameraInfo }])
            return new(raws[0], "the RAW file holds what the sensor recorded, the others are made from such data");

        var fromCamera = lookAlikes.Where(f => f.Origin == PhotoOrigin.Camera).ToList();
        if (fromCamera.Count == 0)
            return new(null, "none of these files has complete camera data");
        if (fromCamera.Count > 1)
            return new(null, "more than one has complete camera data, so they may be separate shots");

        var original = fromCamera[0];
        if (original.IsDamaged)
            return new(null, "the one with complete camera data is damaged");
        if (original.SavedFrom.Count > 0)
            return new(null, "the one with complete camera data was saved again from a more compressed copy");
        if (lookAlikes.Any(f => f.Origin != PhotoOrigin.Upscaled && Pixels(f) > Pixels(original) * SameSizeTolerance))
            return new(null, "the one with complete camera data is not the largest");
        return new(original, "the only one with complete camera data, and no other is larger");
    }

    private static double Pixels(DuplicateFile file) => (double)file.Width * file.Height;
}
