using MediaSorter.Core.Import;
using MediaSorter.Core.Planning;

namespace MediaSorter.Core.Tests;

public class ImportTests
{
    private const string First = "card/DCIM/100CANON/IMG_20210615_100000.png";
    private const string Second = "card/DCIM/100CANON/IMG_20220716_100000.png";

    [Fact]
    public async Task Copies_only_what_the_gallery_lacks_and_leaves_the_card_alone()
    {
        using var temp = CardWithTwoPhotos();
        temp.Write("target/Gallery/Photos/renamed.png", SampleMedia.Png(seed: 1));
        var card = temp.Snapshot("card");

        var scan = await ScanAsync(temp);
        await Importer.RunAsync(scan.Plan, null, CancellationToken.None);

        Assert.Equal((2, 1, 0), (scan.Found, scan.InGallery, scan.RemovedEarlier));
        Assert.Equal(["target/Gallery/Photos/2022/07 July/IMG_20220716_100000.png", "target/Gallery/Photos/renamed.png"], temp.Snapshot("target").Keys.Order(StringComparer.Ordinal));
        Assert.Equal(card, temp.Snapshot("card"));
    }

    [Fact]
    public async Task Second_import_finds_nothing_new_even_when_the_gallery_was_reorganised()
    {
        using var temp = CardWithTwoPhotos();
        await ImportAsync(temp);
        Directory.Move(temp.At("target", "Gallery", "Photos", "2021"), temp.At("target", "Gallery", "Photos", "Holiday"));

        var again = await ScanAsync(temp);

        Assert.Empty(again.Plan.Items);
        Assert.Equal(2, again.InGallery);
    }

    [Fact]
    public async Task Removed_photo_stays_away_until_it_is_asked_for()
    {
        using var temp = CardWithTwoPhotos();
        await ImportAsync(temp);
        File.Delete(temp.At("target", "Gallery", "Photos", "2021", "06 June", "IMG_20210615_100000.png"));

        var again = await ScanAsync(temp);
        Assert.Empty(again.Plan.Items);
        Assert.Equal((1, 1), (again.InGallery, again.RemovedEarlier));

        var onRequest = await ScanAsync(temp, includeRemoved: true);
        Assert.Equal(temp.At(First.Split('/')), Assert.Single(onRequest.Plan.Items).SourcePath);
    }

    [Fact]
    public async Task Removed_photo_is_recognised_after_a_rename_on_the_device()
    {
        using var temp = CardWithTwoPhotos();
        await ImportAsync(temp);
        File.Delete(temp.At("target", "Gallery", "Photos", "2021", "06 June", "IMG_20210615_100000.png"));
        File.Move(temp.At(First.Split('/')), temp.At("card", "DCIM", "other.png"));

        Assert.Equal(1, (await ScanAsync(temp)).RemovedEarlier);
    }

    [Fact]
    public async Task Photo_set_aside_as_a_duplicate_is_not_new()
    {
        using var temp = CardWithTwoPhotos();
        temp.Write("target/Duplicates/a.png", SampleMedia.Png(seed: 1));

        Assert.Equal(1, (await ScanAsync(temp)).InGallery);
    }

    [Fact]
    public async Task Undone_import_can_be_repeated()
    {
        using var temp = CardWithTwoPhotos();
        await ImportAsync(temp);
        await Executor.UndoAsync(Executor.LatestJournal(temp.At("target"))!, null, CancellationToken.None);
        Assert.Empty(temp.Snapshot("target"));

        Assert.Equal(2, (await ScanAsync(temp)).Plan.Items.Count(i => i.IsActionable));
    }

    [Fact]
    public async Task Different_photo_with_the_same_name_is_new()
    {
        using var temp = CardWithTwoPhotos();
        await ImportAsync(temp);
        temp.Write(First, SampleMedia.Png(seed: 9), new DateTime(2024, 1, 2));

        Assert.Equal(1, (await ScanAsync(temp)).Plan.Count(PlanAction.Copy));
    }

    [Fact]
    public async Task Interrupted_import_continues_where_it_stopped()
    {
        using var temp = CardWithTwoPhotos();
        using var cts = new CancellationTokenSource();
        var scan = await ScanAsync(temp);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Importer.RunAsync(scan.Plan, new CancelAtSecondFile(cts), cts.Token));
        Assert.Single(temp.Snapshot("target"));

        var rest = await ScanAsync(temp);
        Assert.Equal((1, 1), (rest.InGallery, rest.Plan.Count(PlanAction.Copy)));
    }

    [Fact]
    public void Reads_the_camera_folders_and_skips_previews_and_hidden_files()
    {
        using var temp = CardWithTwoPhotos();
        temp.Write("card/DCIM/.thumbnails/1.png", SampleMedia.Png());
        temp.Write("card/DCIM/100GOPRO/GL010001.LRV", SampleMedia.Mp4(new DateTime(2022, 1, 1)));
        temp.Write("card/Music/cover.png", SampleMedia.Png());
        temp.Write("card/PRIVATE/M4ROOT/CLIP/C0001.MP4", SampleMedia.Mp4(new DateTime(2022, 1, 1)));

        var names = ImportDevice.At(temp.At("card")).EnumerateFiles(CancellationToken.None).Select(f => f.Name).Order(StringComparer.Ordinal);

        Assert.Equal(["C0001.MP4", "IMG_20210615_100000.png", "IMG_20220716_100000.png"], names);
    }

    [Fact]
    public void Refuses_a_gallery_on_the_device_and_a_source_inside_the_gallery()
    {
        using var temp = CardWithTwoPhotos();
        Assert.Null(Importer.Refusal(temp.At("card"), Options(temp)));
        Assert.NotNull(Importer.Refusal(temp.At("missing"), Options(temp)));
        Assert.NotNull(Importer.Refusal(temp.At("card"), Options(temp) with { TargetRoot = temp.At("card", "sorted") }));
        Assert.NotNull(Importer.Refusal(temp.Folder("target", "Gallery", "Photos"), Options(temp)));
    }

    [Fact]
    public void Only_removable_drives_count_as_cards()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.True(ImportDevice.CanBeCard(@"E:\", DriveType.Removable));
            Assert.False(ImportDevice.CanBeCard(@"D:\", DriveType.Fixed));
        }
        else
        {
            Assert.True(ImportDevice.CanBeCard("/media/user/CANON", DriveType.Fixed));
            Assert.True(ImportDevice.CanBeCard("/Volumes/CANON", DriveType.Fixed));
            Assert.False(ImportDevice.CanBeCard("/", DriveType.Fixed));
        }
    }

    private static TempFolder CardWithTwoPhotos()
    {
        var temp = new TempFolder();
        temp.Write(First, SampleMedia.Png(seed: 1), new DateTime(2021, 6, 15));
        temp.Write(Second, SampleMedia.Png(seed: 2), new DateTime(2022, 7, 16));
        return temp;
    }

    private static SortOptions Options(TempFolder temp) => new()
    {
        Sources = [temp.At("card")],
        TargetRoot = temp.At("target"),
        Template = LayoutTemplate.KindFirst
    };

    private static Task<ImportScan> ScanAsync(TempFolder temp, bool includeRemoved = false) =>
        Importer.ScanAsync(new Planner(), Options(temp), includeRemoved, null, CancellationToken.None);

    private static async Task ImportAsync(TempFolder temp)
    {
        var result = await Importer.RunAsync((await ScanAsync(temp)).Plan, null, CancellationToken.None);
        Assert.Equal((2, 0), (result.Succeeded, result.Failed));
    }

    private sealed class CancelAtSecondFile(CancellationTokenSource source) : IProgress<ProgressInfo>
    {
        public void Report(ProgressInfo value)
        {
            if (value is { Stage: "Copying", Done: 1 })
                source.Cancel();
        }
    }
}
