using System.Text.Json;
using System.Text.Json.Serialization;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Inbox;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InboxHold
{
    Arriving,
    Damaged,
    NotMedia,
    Undone
}

public sealed record InboxEntry(long Size, DateTime ModifiedUtc, DateTime SinceUtc, InboxHold Hold);

internal static class InboxState
{
    private const string FileName = "inbox-state.json";

    public static Dictionary<string, InboxEntry> Load(string stateDirectory)
    {
        try
        {
            var json = File.ReadAllText(Path.Combine(stateDirectory, FileName));
            return new(JsonSerializer.Deserialize<Dictionary<string, InboxEntry>>(json) ?? [], PathRules.Comparer);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new(PathRules.Comparer);
        }
    }

    public static void Save(string stateDirectory, Dictionary<string, InboxEntry> entries)
    {
        var path = Path.Combine(stateDirectory, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(entries));
        File.Move(temp, path, overwrite: true);
    }

    public static void HoldUndone(string targetRoot, IEnumerable<string> files)
    {
        var stateDirectory = Path.Combine(targetRoot, Planner.StateFolder);
        var entries = Load(stateDirectory);
        foreach (var file in files)
            if (Snapshot(file, InboxHold.Undone) is { } entry)
                entries[file] = entry;
        Save(stateDirectory, entries);
    }

    public static InboxEntry? Snapshot(string path, InboxHold hold)
    {
        var info = new FileInfo(path);
        return info.Exists ? new InboxEntry(info.Length, info.LastWriteTimeUtc, DateTime.UtcNow, hold) : null;
    }
}
