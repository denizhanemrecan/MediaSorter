using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.Xmp;
using MetadataDirectory = MetadataExtractor.Directory;

namespace MediaSorter.Core.Analysis;

public enum DateSource
{
    Metadata,
    FileName,
    FileSystem
}

public readonly record struct ResolvedDate(DateTime Value, DateSource Source, string Detail)
{
    public bool IsCaptureDate => Source != DateSource.FileSystem;
    public bool HasTime => Value.TimeOfDay != TimeSpan.Zero;
}

public static partial class DateResolver
{
    private static readonly DateTime MinPlausible = new(1985, 1, 1);

    private static readonly (string Tag, int Priority)[] TagPriorities =
    [
        ("Date/Time Original", 0),
        ("Date/Time Digitized", 1),
        ("Creation Date", 2),
        ("Created", 3),
        ("Creation Time", 3),
        ("Date/Time", 4)
    ];

    private const int LastExifPriority = 2;
    private static readonly string[] XmpDates = ["exif:DateTimeOriginal", "photoshop:DateCreated", "xmp:CreateDate"];

    private static readonly string[] UtcDirectories = ["QuickTime Movie Header", "QuickTime Track Header", "MP4", "MP4 Movie Header"];

    private static readonly Dictionary<string, int> MonthNames = BuildMonthTable();

    public static ResolvedDate Resolve(string path, FileType type)
    {
        if (type.Kind != MediaKind.Unknown && TryFromMetadata(path, out var meta, out var detail))
            return new(meta, DateSource.Metadata, detail);
        if (ContainerDate.TryRead(path, type, out var recorded, out var container) && IsPlausible(recorded))
            return new(recorded, DateSource.Metadata, container);
        if (TryFromFileName(Path.GetFileNameWithoutExtension(path), out var named))
            return new(named, DateSource.FileName, "file name");
        return FromFileSystem(File.GetCreationTime(path), File.GetLastWriteTime(path));
    }

    public static ResolvedDate FromFileSystem(DateTime created, DateTime modified) =>
        IsPlausible(created) && (created <= modified || !IsPlausible(modified))
            ? new(created, DateSource.FileSystem, "created")
            : new(modified, DateSource.FileSystem, "last modified");

    public static bool TryFromMetadata(string path, out DateTime value, out string detail)
    {
        value = default;
        detail = string.Empty;
        IReadOnlyList<MetadataDirectory> directories;
        try
        {
            directories = PhotoMetadata.Read(path);
        }
        catch
        {
            return false;
        }

        int bestPriority = int.MaxValue;
        foreach (var dir in directories)
        {
            foreach (var tag in dir.Tags)
            {
                int priority = PriorityOf(tag.Name);
                if (priority >= bestPriority || !dir.TryGetDateTime(tag.Type, out var dt))
                    continue;
                if (UtcDirectories.Contains(dir.Name, StringComparer.OrdinalIgnoreCase))
                    dt = DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
                if (!IsPlausible(dt))
                    continue;
                bestPriority = priority;
                value = dt;
                detail = $"{dir.Name}: {tag.Name}";
            }
        }
        if (bestPriority <= LastExifPriority || FromText(directories) is not { } written)
            return bestPriority != int.MaxValue;
        (value, detail) = written;
        return true;
    }

    private static (DateTime Value, string Detail)? FromText(IReadOnlyList<MetadataDirectory> directories)
    {
        var properties = directories.OfType<XmpDirectory>().SelectMany(d => d.GetXmpProperties()).ToList();
        foreach (var name in XmpDates)
            foreach (var (key, text) in properties)
                if (key.Equals(name, StringComparison.OrdinalIgnoreCase) && ContainerDate.Parse(text) is { } date && IsPlausible(date))
                    return (date, $"XMP: {name}");

        foreach (var directory in directories.OfType<PngDirectory>())
            if (directory.GetObject(PngDirectory.TagTextualData) is IEnumerable<MetadataExtractor.KeyValuePair> texts)
                foreach (var text in texts)
                    if (text.Key.Equals("Creation Time", StringComparison.OrdinalIgnoreCase) && ContainerDate.Parse(text.Value.ToString()) is { } date && IsPlausible(date))
                        return (date, "PNG: Creation Time");
        return null;
    }

    public static bool TryFromFileName(string name, out DateTime value)
    {
        value = default;
        name = name.Normalize(NormalizationForm.FormC);
        var m = NumericDatePattern().Match(name);
        if (m.Success && TryBuild(m.Groups["y"].Value, m.Groups["m"].Value, m.Groups["d"].Value, m.Groups["H"].Value, m.Groups["M"].Value, m.Groups["S"].Value, out value))
            return true;

        m = WordDatePattern().Match(name);
        if (m.Success && MonthNames.TryGetValue(m.Groups["mon"].Value.ToLowerInvariant(), out int month))
            return TryBuild(m.Groups["y"].Value, month.ToString(CultureInfo.InvariantCulture), m.Groups["d"].Value, m.Groups["H"].Value, m.Groups["M"].Value, string.Empty, out value);

        return false;
    }

    private static bool TryBuild(string y, string mo, string d, string h, string mi, string s, out DateTime value)
    {
        value = default;
        try
        {
            value = new DateTime(
                int.Parse(y, CultureInfo.InvariantCulture),
                int.Parse(mo, CultureInfo.InvariantCulture),
                int.Parse(d, CultureInfo.InvariantCulture),
                h.Length > 0 ? int.Parse(h, CultureInfo.InvariantCulture) : 0,
                mi.Length > 0 ? int.Parse(mi, CultureInfo.InvariantCulture) : 0,
                s.Length > 0 ? int.Parse(s, CultureInfo.InvariantCulture) : 0);
            return IsPlausible(value);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool IsPlausible(DateTime dt) => dt >= MinPlausible && dt <= DateTime.Now.AddDays(1);

    private static int PriorityOf(string tagName)
    {
        foreach (var (tag, priority) in TagPriorities)
            if (tagName.Equals(tag, StringComparison.OrdinalIgnoreCase))
                return priority;
        return int.MaxValue;
    }

    private static Dictionary<string, int> BuildMonthTable()
    {
        var table = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in new[] { CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("tr-TR") })
        {
            for (int i = 0; i < 12; i++)
            {
                table.TryAdd(culture.DateTimeFormat.MonthNames[i].ToLowerInvariant(), i + 1);
                table.TryAdd(culture.DateTimeFormat.AbbreviatedMonthNames[i].ToLowerInvariant().TrimEnd('.'), i + 1);
            }
        }
        return table;
    }

    [GeneratedRegex(@"(?<!\d)(?<y>(?:19|20)\d{2})[-_.]?(?<m>0[1-9]|1[0-2])[-_.]?(?<d>0[1-9]|[12]\d|3[01])(?:[-_ T.]?(?<H>[01]\d|2[0-3])[-_.:]?(?<M>[0-5]\d)(?:[-_.:]?(?<S>[0-5]\d))?)?(?!\d)")]
    private static partial Regex NumericDatePattern();

    [GeneratedRegex(@"(?<!\d)(?<d>[0-3]?\d)[-_ ](?<mon>\p{L}{3,9})[-_ ](?<y>(?:19|20)\d{2})(?:[-_ ](?<H>[01]?\d|2[0-3])[.:_](?<M>[0-5]\d))?", RegexOptions.IgnoreCase)]
    private static partial Regex WordDatePattern();
}
