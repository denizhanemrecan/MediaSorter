using MediaSorter.Core.Analysis;
using MediaSorter.Core.People;
using MediaSorter.Core.Planning;
using MediaSorter.Core.Skips;
using MediaSorter.Core.Tools;

namespace MediaSorter.Core.Tests;

public class PeopleTests
{
    private static readonly SeenFace Anna = Face(1), Ben = Face(2);

    [FfmpegFact]
    public async Task Looks_at_a_file_only_once_and_remembers_it()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.png", SampleMedia.Png(seed: 1));
        temp.Write("in/b.png", SampleMedia.Png(seed: 2));
        var reader = new FakeReader(Anna);

        Assert.Equal((2, 0, 2), Counts(await ScanAsync(temp, reader)));
        Assert.Equal((0, 2, 0), Counts(await ScanAsync(temp, reader)));
        Assert.Equal(2, reader.Pictures);
        Assert.Equal(2, Assert.Single(PeopleLibrary.Load(temp.At("people")).People).Files.Count);
    }

    [FfmpegFact]
    public async Task Counts_a_copy_once_and_follows_a_moved_file()
    {
        using var temp = new TempFolder();
        var original = temp.Write("in/a.png", SampleMedia.Png(seed: 1));
        temp.Write("in/copy of a.png", SampleMedia.Png(seed: 1));
        var reader = new FakeReader(Anna);
        await ScanAsync(temp, reader);
        Assert.Single(PeopleLibrary.Load(temp.At("people")).Files);

        var library = PeopleLibrary.Load(temp.At("people"));
        library.Name(library.People[0].Id, "Anna");
        library.Save();
        File.Delete(temp.At("in", "copy of a.png"));
        if (File.Exists(original))
            File.Delete(original);
        temp.Write("in/2020/renamed.png", SampleMedia.Png(seed: 1));
        await ScanAsync(temp, reader);

        var anna = Assert.Single(PeopleLibrary.Load(temp.At("people")).People);
        Assert.Equal(("Anna", temp.At("in", "2020", "renamed.png")), (anna.Name, Assert.Single(anna.Files).Path));
        Assert.Equal(1, reader.Pictures);
    }

    [FfmpegFact]
    public async Task Looks_again_when_the_picture_changed_and_forgets_deleted_files()
    {
        using var temp = new TempFolder();
        var changed = temp.Write("in/a.png", SampleMedia.Png(seed: 1));
        var deleted = temp.Write("in/b.png", SampleMedia.Png(seed: 2));
        var reader = new FakeReader(Anna);
        await ScanAsync(temp, reader);
        File.WriteAllBytes(changed, SampleMedia.Png(seed: 3, width: 200));
        File.Delete(deleted);

        Assert.Equal((1, 0, 1), Counts(await ScanAsync(temp, reader)));
        Assert.Equal(changed, Assert.Single(PeopleLibrary.Load(temp.At("people")).Files).Path);
    }

    [FfmpegFact]
    public async Task Keeps_what_was_found_when_cancelled()
    {
        using var temp = new TempFolder();
        for (int i = 0; i < 40; i++)
            temp.Write($"in/{i}.png", SampleMedia.Png(seed: i + 1));
        using var cancel = new CancellationTokenSource();
        var reader = new FakeReader(Anna) { AfterPicture = n => { if (n == 3) cancel.Cancel(); } };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ScanAsync(temp, reader, cancel.Token));

        int kept = PeopleLibrary.Load(temp.At("people")).Files.Count;
        Assert.InRange(kept, 1, 20);
        Assert.Equal((40 - kept, kept, 40 - kept), Counts(await ScanAsync(temp, reader)));
    }

    [Fact]
    public async Task Says_that_ffmpeg_is_missing_for_every_file()
    {
        using var temp = new TempFolder();
        temp.Write("in/a.png", SampleMedia.Png());
        var result = await PeopleScan.RunAsync(PeopleLibrary.Load(temp.At("people")), [temp.At("in")], null, new FakeReader(Anna), null, CancellationToken.None);
        Assert.Equal((SkipReason.NeedsFfmpeg, SkipStep.Faces), (Assert.Single(result.Skipped).Reason, result.Skipped[0].Step));
    }

    [Fact]
    public void Two_faces_in_one_picture_are_never_the_same_person()
    {
        var library = Library(FileWith("a", Anna, Anna), FileWith("b", Anna));
        Assert.Equal([2, 1], library.People.Select(p => p.Files.Count));
    }

    [Fact]
    public void The_same_name_joins_two_people_and_a_new_picture_finds_its_name()
    {
        var library = Library(FileWith("a", Anna), FileWith("b", Ben));
        library.Name(library.People[0].Id, "Anna");
        library.Name(library.People[1].Id, " anna ");

        var anna = Assert.Single(library.People);
        Assert.Equal(("Anna", 2), (anna.Name, anna.Files.Count));
        library.Put(FileWith("c", Ben));
        library.Group();
        Assert.Equal(3, Assert.Single(library.People).Files.Count);
    }

    [Fact]
    public void A_picture_taken_out_stays_out()
    {
        var library = Library(FileWith("a", Anna), FileWith("b", Anna), FileWith("c", Anna));
        var person = Assert.Single(library.People);
        library.Name(person.Id, "Anna");
        library.TakeOut(person.Id, [person.Faces.Single(f => f.File.Path == "c").Face]);
        library.Group();

        Assert.Equal([("Anna", 2), ("", 1)], library.People.Select(p => (p.Name, p.Files.Count)));
        library.Name(library.People[1].Id, "Anna");
        library.Group();
        Assert.Equal(3, Assert.Single(library.People).Files.Count);
    }

    [Fact]
    public void Two_named_people_are_never_joined_by_themselves()
    {
        var library = Library(FileWith("a", Anna), FileWith("b", Ben));
        library.Name(library.People[0].Id, "Anna");
        library.Name(library.People[1].Id, "Anna's twin");
        for (int i = 0; i < 5; i++)
            library.Put(FileWith($"more {i}", Anna));
        library.Group();
        Assert.Equal(2, library.People.Count);
    }

    [Fact]
    public async Task Copies_only_that_persons_files_once_and_undo_removes_them()
    {
        using var temp = new TempFolder();
        var both = temp.Write("in/both.png", SampleMedia.Png(seed: 1));
        var alone = temp.Write("in/x/alone.png", SampleMedia.Png(seed: 2));
        var other = temp.Write("in/other.png", SampleMedia.Png(seed: 3));
        var library = Library(FileWith(both, Anna, Ben), FileWith(alone, Anna), FileWith(other, Ben));
        var anna = library.People.Single(p => p.Files.Any(f => f.Path == alone));
        library.Name(anna.Id, "Anna: K/M");
        var before = temp.Snapshot("in");

        var copy = await PeopleCopier.CopyAsync(library.Find(anna.Id)!, temp.At("out"), null, CancellationToken.None);
        var again = await PeopleCopier.CopyAsync(library.Find(anna.Id)!, temp.At("out"), null, CancellationToken.None);

        Assert.Equal((2, 0), (copy.Result.Succeeded, copy.Result.Failed));
        Assert.Equal((0, 2), (again.Result.Succeeded, again.AlreadyThere));
        Assert.Equal(["alone.png", "both.png"], Directory.EnumerateFiles(temp.At("out", "People", "Anna_ K_M")).Select(Path.GetFileName).Order());
        Assert.Equal(before, temp.Snapshot("in"));
        var undone = await Executor.UndoAsync(copy.Result.JournalPath, null, CancellationToken.None);
        Assert.Equal((2, 0), (undone.Succeeded, undone.Failed));
        Assert.Equal(before, temp.Snapshot("in"));
        Assert.False(Directory.Exists(temp.At("out", "People", "Anna_ K_M")));
    }

    [Fact]
    public void Deleting_the_face_data_leaves_nothing_behind()
    {
        using var temp = new TempFolder();
        var library = PeopleLibrary.Load(temp.At("people"));
        library.Put(FileWith("a", Anna));
        library.Group();
        library.Save();
        Assert.True(PeopleLibrary.Exists(temp.At("people")));

        PeopleLibrary.DeleteAll(temp.At("people"));

        Assert.False(Directory.Exists(temp.At("people")));
        Assert.Empty(PeopleLibrary.Load(temp.At("people")).Files);
    }

    [Fact]
    public void Unreadable_face_data_is_reported_and_not_overwritten()
    {
        using var temp = new TempFolder();
        temp.Write("people/faces.json", "{ broken"u8.ToArray());
        Assert.Throws<IOException>(() => PeopleLibrary.Load(temp.At("people")));
        PeopleLibrary.DeleteAll(temp.At("people"));
        Assert.Empty(PeopleLibrary.Load(temp.At("people")).People);
    }

    [FfmpegFact]
    public async Task Finds_a_person_who_appears_late_in_an_animation()
    {
        using var temp = new TempFolder();
        temp.Folder("in");
        await FaceSamples.RunAsync("-f", "lavfi", "-i", "color=gray:size=320x480:rate=5:duration=2", "-loop", "1", "-t", "2", "-r", "5", "-i", FaceSamples.Man,
            "-filter_complex", "[0][1]concat", temp.At("in", "late.gif"));
        using var reader = new FaceReader(FaceReader.Locate()!);
        var library = PeopleLibrary.Load(temp.At("people"));
        await PeopleScan.RunAsync(library, [temp.At("in")], FfmpegTools.Locate(), reader, null, CancellationToken.None);
        Assert.Single(library.People);
    }

    [FfmpegFact]
    public async Task Finds_small_faces_huge_faces_and_turned_photos()
    {
        using var temp = new TempFolder();
        temp.Folder("in");
        await FaceSamples.RunAsync("-i", FaceSamples.Woman, "-vf", "scale=160:-1,pad=1600:1200:1200:700", "-frames:v", "1", temp.At("in", "small.png"));
        await FaceSamples.RunAsync("-i", FaceSamples.Woman, "-vf", "crop=170:200:75:90,scale=1500:-1", "-frames:v", "1", temp.At("in", "huge.png"));
        await FaceSamples.RunAsync("-i", FaceSamples.Woman, "-vf", "transpose=2", "-q:v", "2", "-frames:v", "1", temp.At("turned.jpg"));
        temp.Write("in/turned.jpg", Turned(File.ReadAllBytes(temp.At("turned.jpg"))));
        using var reader = new FaceReader(FaceReader.Locate()!);
        var library = PeopleLibrary.Load(temp.At("people"));
        await PeopleScan.RunAsync(library, [temp.At("in")], FfmpegTools.Locate(), reader, null, CancellationToken.None);
        Assert.Equal(3, Assert.Single(library.People).Files.Count);
    }

    private static byte[] Turned(byte[] jpeg)
    {
        byte[] exif = [.. "Exif\0\0"u8, .. "II*\0"u8, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
        return [0xFF, 0xD8, 0xFF, 0xE1, 0, (byte)(exif.Length + 2), .. exif, .. jpeg[2..]];
    }

    private static Task<PeopleScanResult> ScanAsync(TempFolder temp, IFaceReader reader, CancellationToken ct = default) =>
        PeopleScan.RunAsync(PeopleLibrary.Load(temp.At("people")), [temp.At("in")], FfmpegTools.Locate(), reader, null, ct);

    private static (int, int, int) Counts(PeopleScanResult result) => (result.Looked, result.Unchanged, result.WithFaces);

    private static PeopleLibrary Library(params KnownFile[] files)
    {
        var library = PeopleLibrary.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        foreach (var file in files)
            library.Put(file);
        library.Group();
        return library;
    }

    private static KnownFile FileWith(string path, params SeenFace[] faces)
    {
        var info = new FileInfo(path);
        return new KnownFile
        {
            Path = path, Size = info.Exists ? info.Length : 1, ModifiedTicks = info.Exists ? info.LastWriteTimeUtc.Ticks : 1, Content = path, Type = new FileType(MediaKind.Photo, "PNG", ".png"),
            Faces = [.. faces.Select(f => new KnownFace { Area = f.Area, Signature = f.Signature })]
        };
    }

    private static SeenFace Face(int seed)
    {
        var random = new Random(seed);
        return new SeenFace(new FaceArea(0.2f, 0.2f, 0.3f, 0.3f), FaceSignature.Pack([.. Enumerable.Range(0, FaceSignature.Length).Select(_ => random.NextSingle() - 0.5f)]));
    }

    private sealed class FakeReader(params SeenFace[] faces) : IFaceReader
    {
        private int _pictures;

        public int Pictures => _pictures;
        public Action<int>? AfterPicture { get; init; }

        public IReadOnlyList<SeenFace> Read(RgbPicture picture)
        {
            int count = Interlocked.Increment(ref _pictures);
            AfterPicture?.Invoke(count);
            return faces;
        }
    }
}
