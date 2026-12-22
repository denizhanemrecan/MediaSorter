using MediaSorter.Core.Planning;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class MoveAndUndoTests
{
    private static readonly DateTime Taken = new(2021, 6, 15, 12, 0, 0);

    [Fact]
    public async Task Undoing_a_move_restores_every_file()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken, seed: 1));
        temp.Write("in/deep/b.png", SampleMedia.Jpeg(Taken, seed: 2));
        temp.Write("in/deep/a.jpg", SampleMedia.Jpeg(Taken, seed: 3));
        var before = temp.Snapshot("in");

        var moved = await SortAsync(temp, move: true);
        Assert.Empty(temp.Snapshot("in"));

        var undone = await UndoAsync(moved);

        Assert.Empty(undone.Skipped);
        Assert.Equal(before, temp.Snapshot("in"));
        Assert.Empty(temp.Snapshot("out"));
        Assert.Null(Executor.LatestJournal(temp.At("out")));
    }

    [Fact]
    public async Task Undoing_a_copy_removes_only_the_copies()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken));
        temp.Write("out/Gallery/mine.txt", "keep"u8.ToArray());
        var before = temp.Snapshot("in");

        await UndoAsync(await SortAsync(temp, move: false));

        Assert.Equal(before, temp.Snapshot("in"));
        Assert.Equal("out/Gallery/mine.txt", Assert.Single(temp.Snapshot("out")).Key);
    }

    [Fact]
    public async Task Undoing_a_copy_keeps_it_when_the_original_is_gone()
    {
        using var temp = new TempFolder();
        var original = temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken));
        var copied = await SortAsync(temp, move: false);
        File.Delete(original);

        var undone = await UndoAsync(copied);

        Assert.Single(undone.Skipped);
        Assert.Single(temp.Snapshot("out"));
    }

    [Fact]
    public async Task Undo_never_overwrites_a_new_file_at_the_old_place()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.jpg", SampleMedia.Jpeg(Taken));
        var moved = await SortAsync(temp, move: true);
        temp.Write("in/a.jpg", "new"u8.ToArray());

        var undone = await UndoAsync(moved);

        Assert.Single(undone.Skipped);
        Assert.Equal("new", File.ReadAllText(temp.At("in", "a.jpg")));
        Assert.Single(temp.Snapshot("out"));
    }

    [Fact]
    public async Task Runs_in_quick_succession_keep_separate_journals()
    {
        using var temp = new TempFolder();
        var journals = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            temp.Write($"in/{i}.jpg", SampleMedia.Jpeg(Taken, seed: i));
            journals.Add((await SortAsync(temp, move: true)).JournalPath);
        }

        Assert.Equal(5, journals.Distinct().Count());
        Assert.Equal(journals[^1], Executor.LatestJournal(temp.At("out")));
        Assert.All(journals, j => Assert.Single(File.ReadAllLines(j)));
    }

    [UnixFact]
    public async Task Names_with_tabs_and_line_breaks_can_be_undone()
    {
        using var temp = new TempFolder();
        temp.Write("in/a\tb\nc.jpg", SampleMedia.Jpeg(Taken));
        var before = temp.Snapshot("in");

        await UndoAsync(await SortAsync(temp, move: true));

        Assert.Equal(before, temp.Snapshot("in"));
    }

    [Theory]
    [InlineData("/in/a.jpg", "/out/a.jpg")]
    [InlineData(@"C:\in\100%25.jpg", @"D:\out\100%25.jpg")]
    [InlineData("/in/a\tb\r\n%09.jpg", "/out/ğ\t.jpg")]
    public void Journal_lines_survive_a_round_trip(string source, string destination)
    {
        var entry = new JournalEntry(JournalEntry.Move, source, destination);
        var line = entry.Format();

        Assert.DoesNotContain('\n', line);
        Assert.Equal(entry, JournalEntry.Parse(line));
    }

    [Fact]
    public async Task Move_refuses_to_replace_an_existing_file()
    {
        using var temp = new TempFolder();
        var source = temp.Write("a", [1]);
        var occupied = temp.Write("b", [2]);

        await Assert.ThrowsAnyAsync<IOException>(() => VerifiedMove.MoveAsync(source, occupied, CancellationToken.None));

        Assert.Equal([1], File.ReadAllBytes(source));
        Assert.Equal([2], File.ReadAllBytes(occupied));
    }

    [LinuxFact]
    public async Task Moves_between_drives_are_copied_and_checked()
    {
        using var temp = new TempFolder();
        var shared = Directory.CreateDirectory(Path.Combine("/dev/shm", Path.GetRandomFileName())).FullName;
        try
        {
            var modified = new DateTime(2020, 1, 2, 3, 4, 5);
            var source = temp.Write("a.jpg", SampleMedia.Jpeg(), modified);
            var destination = Path.Combine(shared, "a.jpg");
            var staging = Path.Combine(shared, "staging");

            await VerifiedMove.MoveAsync(source, destination, CancellationToken.None, staging);

            Assert.True(Directory.Exists(staging));
            Assert.False(File.Exists(source));
            Assert.Equal(SampleMedia.Jpeg(), File.ReadAllBytes(destination));
            Assert.Equal(modified, File.GetLastWriteTime(destination));
        }
        finally
        {
            Directory.Delete(shared, recursive: true);
        }
    }

    [Theory]
    [InlineData("/home/me/a.jpg", "/")]
    [InlineData("/mnt/usb/a.jpg", "/mnt/usb")]
    [InlineData("/mnt/usb2/a.jpg", "/")]
    public void Finds_the_drive_of_a_path(string path, string mount) =>
        Assert.Equal(mount, Volume.MountOf(path, ["/", "/mnt/usb"]));

    [Fact]
    public void Only_one_run_can_work_in_a_folder()
    {
        using var temp = new TempFolder();
        using (var first = RunLock.TryAcquire(temp.Root, "target"))
        {
            Assert.NotNull(first);
            Assert.Null(RunLock.TryAcquire(temp.Root, "target"));
        }
        using var next = RunLock.TryAcquire(temp.Root, "target");
        Assert.NotNull(next);
    }

    private static async Task<ExecutionResult> SortAsync(TempFolder temp, bool move)
    {
        var plan = await new Planner().BuildAsync(Samples.Sort(temp, move), null, CancellationToken.None);
        var result = await Executor.ExecuteAsync(plan, null, CancellationToken.None);
        Assert.Empty(result.Skipped);
        return result;
    }

    private static Task<ExecutionResult> UndoAsync(ExecutionResult run) => Executor.UndoAsync(run.JournalPath, null, CancellationToken.None);
}
