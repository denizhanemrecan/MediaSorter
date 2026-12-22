using MediaSorter.Core.Inbox;
using MediaSorter.Core.Planning;

namespace MediaSorter.Core.Tests;

public class InboxTests
{
    [Fact]
    public async Task Moves_settled_photos_and_leaves_the_rest()
    {
        using var temp = new TempFolder();
        temp.Write("inbox/20210615.png", SampleMedia.Png());
        temp.Write("inbox/notes.txt", "hello"u8.ToArray());
        temp.Write("inbox/b.png.crdownload", SampleMedia.Png(seed: 2));

        var result = await RunAsync(temp, TimeSpan.Zero);

        Assert.Equal(1, result.Sorted);
        Assert.Equal(1, result.LeftAlone);
        Assert.Equal("target/Gallery/Photos/2021/06 June/20210615.png", Assert.Single(temp.Snapshot("target")).Key);
        Assert.Equal(["inbox/b.png.crdownload", "inbox/notes.txt"], temp.Snapshot("inbox").Keys.Order());
    }

    [Fact]
    public async Task Waits_for_files_that_are_still_arriving()
    {
        using var temp = new TempFolder();
        temp.Write("inbox/20210615.png", SampleMedia.Png());

        var result = await RunAsync(temp, TimeSpan.FromHours(1));

        Assert.Equal(0, result.Moved);
        Assert.Equal(1, result.Waiting);
        Assert.Single(temp.Snapshot("inbox"));
    }

    [Fact]
    public async Task Damaged_photo_stays_in_the_inbox_at_first()
    {
        using var temp = new TempFolder();
        temp.Write("inbox/20210615.png", SampleMedia.Png()[..^12]);

        var result = await RunAsync(temp, TimeSpan.Zero);

        Assert.Equal(0, result.Moved);
        Assert.Equal(1, result.Damaged);
        Assert.Single(temp.Snapshot("inbox"));
    }

    [Fact]
    public async Task Photo_already_in_the_gallery_goes_to_duplicates()
    {
        using var temp = new TempFolder();
        temp.Write("target/Gallery/Photos/old.png", SampleMedia.Png());
        temp.Write("inbox/20210615.png", SampleMedia.Png());

        var result = await RunAsync(temp, TimeSpan.Zero);

        Assert.Equal(1, result.Duplicates);
        Assert.True(File.Exists(temp.At("target", "Duplicates", "20210615.png")));
    }

    [Fact]
    public async Task Undone_files_are_not_sorted_again()
    {
        using var temp = new TempFolder();
        temp.Write("inbox/20210615.png", SampleMedia.Png());
        await RunAsync(temp, TimeSpan.Zero);

        var journal = Executor.LatestJournal(temp.At("target"), inbox: true);
        Assert.NotNull(journal);
        Assert.Null(Executor.LatestJournal(temp.At("target")));
        await Executor.UndoAsync(journal, null, CancellationToken.None);
        var again = await RunAsync(temp, TimeSpan.Zero);

        Assert.Equal(0, again.Moved);
        Assert.Single(temp.Snapshot("inbox"));
    }

    [UnixFact]
    public async Task Links_to_files_elsewhere_are_left_alone()
    {
        using var temp = new TempFolder();
        var elsewhere = temp.Write("elsewhere/20210615.png", SampleMedia.Png());
        File.CreateSymbolicLink(Path.Combine(temp.Folder("inbox"), "link.png"), elsewhere);

        Assert.Equal(0, (await RunAsync(temp, TimeSpan.Zero)).Moved);
        Assert.True(File.Exists(elsewhere));
    }

    [Fact]
    public void Refuses_folders_that_are_not_safe_to_empty()
    {
        using var temp = new TempFolder();
        var target = temp.Folder("target");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var system = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : "/usr/bin";

        Assert.Null(new InboxJob(temp.Folder("inbox"), target).Validate());
        Assert.NotNull(new InboxJob(home, target).Validate());
        Assert.NotNull(new InboxJob(Path.GetPathRoot(target)!, target).Validate());
        Assert.NotNull(new InboxJob(system, target).Validate());
        Assert.NotNull(new InboxJob(temp.Root, target).Validate());
        Assert.NotNull(new InboxJob(temp.Folder("target", "Gallery"), target).Validate());
        Assert.NotNull(new InboxJob(temp.At("missing"), target).Validate());
    }

    private static Task<InboxResult> RunAsync(TempFolder temp, TimeSpan settle)
    {
        temp.Folder("inbox");
        return InboxSorter.RunAsync(new InboxJob(temp.At("inbox"), temp.Folder("target")), settle, waitForSettle: false, 2, null, CancellationToken.None);
    }
}
