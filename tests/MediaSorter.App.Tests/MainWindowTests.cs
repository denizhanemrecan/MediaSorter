using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MediaSorter.Core.Import;

namespace MediaSorter.App.Tests;

public sealed class MainWindowTests(HeadlessApp app) : IClassFixture<HeadlessApp>
{
    [Fact]
    public Task Sorting_a_folder_goes_from_review_to_done_and_back_with_undo() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        temp.Write("Camera/first.jpg", SampleMedia.Jpeg(new DateTime(2020, 9, 8, 10, 0, 0)));
        temp.Write("Camera/second.jpg", SampleMedia.Jpeg(new DateTime(2021, 5, 2, 10, 0, 0), seed: 2));
        temp.Write("Camera/notes.txt", "hello"u8.ToArray());
        var window = Show();
        var model = window.ViewModel;
        model.VerifyPhotos = false;
        await HeadlessApp.CaptureAsync(window, "start");

        model.AddSources([temp.At("Camera")]);
        await HeadlessApp.WaitUntilAsync(() => model.Screen == AppScreen.Review && !model.IsBusy, "the review");
        await HeadlessApp.CaptureAsync(window, "review");
        Assert.Contains("2 files", model.ExecuteLabel);

        await model.SortCommand.ExecuteAsync(null);
        Assert.Equal(AppScreen.Done, model.Screen);
        await HeadlessApp.CaptureAsync(window, "done");
        Assert.Equal(2, CountPhotos(model.TargetRoot));

        await model.UndoRunCommand.ExecuteAsync(null);
        Assert.Equal(0, CountPhotos(model.TargetRoot));
        Assert.True(File.Exists(temp.At("Camera", "first.jpg")));
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task File_list_filters_by_category_and_search() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        temp.Write("Camera/first.jpg", SampleMedia.Jpeg(new DateTime(2020, 9, 8, 10, 0, 0)));
        temp.Write("Camera/wrong name.png", SampleMedia.Jpeg(new DateTime(2021, 5, 2, 10, 0, 0), seed: 2));
        temp.Write("Camera/notes.txt", "hello"u8.ToArray());
        var window = Show();
        var model = window.ViewModel;
        model.VerifyPhotos = false;
        model.AddSources([temp.At("Camera")]);
        await HeadlessApp.WaitUntilAsync(() => model.Screen == AppScreen.Review && !model.IsBusy, "the review");

        model.ShowFilesCommand.Execute(null);
        await HeadlessApp.CaptureAsync(window, "files");
        Assert.Equal(3, model.RowsView.Count);

        model.Search = "first";
        Assert.Equal("first.jpg", Assert.Single(model.RowsView.Cast<PlanRow>()).FileName);
        model.Search = "";
        model.ShowFilesCommand.Execute(model.Categories.Single(c => c.Label == "Wrong extension"));
        Assert.Equal("wrong name.png", Assert.Single(model.RowsView.Cast<PlanRow>()).FileName);
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task Duplicates_show_thumbnails_and_the_kept_photo_can_be_changed() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        temp.Write("Camera/a.png", SampleMedia.Png(seed: 1));
        temp.Write("Camera/a copy.png", SampleMedia.Png(seed: 1));
        temp.Write("Camera/a edited.png", SampleMedia.Png(seed: 1, comment: "edited"));
        var window = Show();
        var model = window.ViewModel;
        if (!model.HasFfmpeg)
            return;
        model.Sources.Add(temp.At("Camera"));
        await model.FindDuplicatesCommand.ExecuteAsync(null);
        Assert.Equal(AppScreen.Duplicates, model.Screen);
        Assert.Single(model.ExactGroups);

        var group = Assert.Single(model.SamePixelsGroups);
        await HeadlessApp.WaitUntilAsync(() => group.Tiles.All(t => t.Thumbnail.Image is not null), "the thumbnails");
        await HeadlessApp.CaptureAsync(window, "duplicates");

        var other = group.Tiles[1];
        var keepButtons = window.GetVisualDescendants().OfType<RadioButton>().ToList();
        keepButtons.Single(b => b.DataContext == other).IsChecked = true;
        Assert.Same(other, group.Keep);
        Assert.Equal("PNG", other.SizeText);
        Assert.Contains("kept one", group.Tiles[0].SizeText + group.Tiles[0].SizeDetails, StringComparison.OrdinalIgnoreCase);
        Assert.Single(keepButtons, b => b.IsChecked == true);
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task Look_alikes_show_the_original_when_the_evidence_is_strong() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        var window = Show();
        var model = window.ViewModel;
        if (model.Ffmpeg is not { } ffmpeg)
            return;
        temp.Write("plain.png", SampleMedia.Png(seed: 1));
        await ffmpeg.RunFfmpegAsync(["-v", "error", "-i", temp.At("plain.png"), "-q:v", "2", temp.At("plain.jpg")], CancellationToken.None);
        var taken = new DateTime(2020, 5, 4, 17, 31, 30);
        var jpeg = File.ReadAllBytes(temp.At("plain.jpg"));
        temp.Write("Camera/edited.jpg", SampleMedia.WithCameraData(jpeg, taken, savedAt: taken.AddDays(4)));
        temp.Write("Camera/from camera.jpg", SampleMedia.WithCameraData(jpeg, taken));
        temp.Write("Camera/plain a.png", SampleMedia.Png(seed: 5));
        temp.Write("Camera/plain b.png", SampleMedia.Png(seed: 5, changedPixel: true));
        temp.Write("Camera/IMG-20180122-WA0027.png", SampleMedia.Png(seed: 1, changedPixel: true));
        model.Sources.Add(temp.At("Camera"));
        await model.FindDuplicatesCommand.ExecuteAsync(null);

        Assert.Equal("from camera.jpg", Assert.Single(model.SamePixelsGroups).KeepName);
        var certain = Assert.Single(model.SimilarGroups, g => g.HasStrongEvidence);
        Assert.Equal("from camera.jpg", certain.KeepName);
        Assert.Equal("Original: from camera.jpg", certain.VerdictTitle);
        Assert.Single(model.SimilarGroups, g => g.IsUncertain);
        Assert.Equal(0, model.SelectedSimilarCount);
        await HeadlessApp.WaitUntilAsync(() => model.SimilarGroups.SelectMany(g => g.Tiles).All(t => t.Thumbnail.Image is not null), "the thumbnails");
        window.GetVisualDescendants().OfType<TextBlock>().Last(t => t.Text == "Keep" || t.DataContext is DuplicateTile).BringIntoView();
        await HeadlessApp.CaptureAsync(window, "original-evidence");
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task Look_alike_videos_show_a_frame_the_length_and_the_size_reason() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        var window = Show();
        var model = window.ViewModel;
        if (model.Ffmpeg is not { } ffmpeg)
            return;
        temp.Folder("Camera");
        await ffmpeg.RunFfmpegAsync(["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=25:duration=4", "-f", "lavfi", "-i", "sine=duration=4", "-c:v", "mpeg4", "-q:v", "3", "-c:a", "aac",
            "-metadata", "com.apple.quicktime.make=Apple", "-metadata", "com.apple.quicktime.model=iPhone 13", "-movflags", "use_metadata_tags", "-fflags", "+bitexact", temp.At("Camera", "IMG_0001.mov")], CancellationToken.None);
        await ffmpeg.RunFfmpegAsync(["-v", "error", "-i", temp.At("Camera", "IMG_0001.mov"), "-vf", "scale=640:360", "-c:v", "mpeg4", "-b:v", "300k", "-map_metadata", "-1", "-fflags", "+bitexact",
            temp.At("Camera", "VID-20230226-WA0001.mp4")], CancellationToken.None);
        model.Sources.Add(temp.At("Camera"));
        await model.FindDuplicatesCommand.ExecuteAsync(null);

        var group = Assert.Single(model.SimilarGroups);
        Assert.Equal("Original: IMG_0001.mov", group.VerdictTitle);
        Assert.Equal("1280×720 · 0:04", group.Tiles.Single(t => t.IsKeep).Resolution);
        Assert.Contains("fewer pixels", group.Tiles.Single(t => !t.IsKeep).SizeText);
        await HeadlessApp.WaitUntilAsync(() => group.Tiles.All(t => t.Thumbnail.Image is not null), "the video frames");
        await HeadlessApp.CaptureAsync(window, "look-alike-videos");
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task Copies_are_deleted_only_after_the_warning_is_confirmed() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        temp.Write("Camera/a.png", SampleMedia.Png(seed: 1));
        temp.Write("Camera/a copy.png", SampleMedia.Png(seed: 1));
        var window = Show();
        var model = window.ViewModel;
        model.Sources.Add(temp.At("Camera"));
        await model.FindDuplicatesCommand.ExecuteAsync(null);

        model.DeleteExactCommand.Execute(null);
        await HeadlessApp.CaptureAsync(window, "delete-warning");
        Assert.Contains("can't be undone", model.DeletePrompt!.Warning);
        Assert.Equal(temp.At("Camera", "a copy.png"), Assert.Single(model.DeletePrompt.Paths));
        Assert.True(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CancelButton").IsFocused);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(model.DeletePrompt);
        Assert.True(File.Exists(temp.At("Camera", "a copy.png")));

        model.DeleteExactCommand.Execute(null);
        await model.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.False(File.Exists(temp.At("Camera", "a copy.png")));
        Assert.True(File.Exists(temp.At("Camera", "a.png")));
        Assert.Empty(model.ExactGroups);
        Assert.Equal("Identical copies deleted", model.DuplicatesHeadline);
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task Settings_change_the_layout_and_the_move_option() => app.RunAsync(async () =>
    {
        var window = Show();
        var model = window.ViewModel;
        model.OpenSettingsCommand.Execute(null);
        await HeadlessApp.CaptureAsync(window, "settings");

        var toggles = window.GetVisualDescendants().OfType<CheckBox>().Where(c => c.IsEffectivelyVisible).ToList();
        toggles.First(c => c.Name is not ("RenameToggle" or "CityToggle")).IsChecked = true;
        Assert.True(model.Move);
        var layouts = window.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible && c.ItemCount == MainViewModel.LayoutOptions.Count);
        layouts.SelectedIndex = layouts.ItemCount - 1;
        Assert.True(model.IsCustomLayout);
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task Turning_on_names_by_date_updates_the_plan_without_a_new_check() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        temp.Write("Camera/IMG_0001.jpg", SampleMedia.Jpeg(new DateTime(2016, 1, 14, 11, 52, 0)));
        temp.Write("Camera/IMG_0002.jpg", SampleMedia.Jpeg(seed: 2));
        var window = Show();
        var model = window.ViewModel;
        model.VerifyPhotos = false;
        model.AddSources([temp.At("Camera")]);
        await HeadlessApp.WaitUntilAsync(() => model.Screen == AppScreen.Review && !model.IsBusy, "the review");
        Assert.False(model.IsNamingByDate);
        var row = model.Rows[0];

        model.OpenSettingsCommand.Execute(null);
        model.RenameByDate = true;
        model.NameText = "İş";
        Assert.Contains("İş 14 Jan 2016 11.52.jpg", model.NameExample);
        await HeadlessApp.CaptureAsync(window, "settings-names");
        model.CloseSettingsCommand.Execute(null);
        await HeadlessApp.WaitUntilAsync(() => !model.IsBusy && model.IsNamingByDate, "the new names");
        await HeadlessApp.CaptureAsync(window, "review-names");
        Assert.Same(row, model.Rows[0]);
        Assert.Contains("1 file has no reliable date", model.NamingNote);

        await model.SortCommand.ExecuteAsync(null);
        Assert.Equal(["IMG_0002.jpg", "İş 14 Jan 2016 11.52.jpg"],
            Directory.EnumerateFiles(model.TargetRoot, "*.jpg", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task City_folders_are_off_until_turned_on_and_need_no_new_check() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        temp.Write("Camera/20190705_132030.heic", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "sample.heic")));
        temp.Write("Camera/20190705_140000.jpg", SampleMedia.Jpeg());
        temp.Write("Camera/20190705_150000.gif", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "sample.gif")));
        var window = Show();
        var model = window.ViewModel;
        model.VerifyPhotos = false;
        model.AddSources([temp.At("Camera")]);
        await HeadlessApp.WaitUntilAsync(() => model.Screen == AppScreen.Review && !model.IsBusy, "the review");
        Assert.False(model.IsSortingByCity);
        var row = model.Rows[0];

        model.OpenSettingsCommand.Execute(null);
        await HeadlessApp.CaptureAsync(window, "settings");
        window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "CityToggle").IsChecked = true;
        Assert.Contains("Istanbul", model.LayoutPreview);
        await HeadlessApp.CaptureAsync(window, "settings-cities");
        model.CloseSettingsCommand.Execute(null);
        await HeadlessApp.WaitUntilAsync(() => !model.IsBusy && model.IsSortingByCity, "the city folders");
        await HeadlessApp.CaptureAsync(window, "review-cities");
        Assert.Same(row, model.Rows[0]);
        Assert.StartsWith("City folder: Istanbul.", model.CityNote);
        Assert.Contains("(GIF)", model.CityNote);
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task Connected_card_is_offered_and_only_new_files_are_imported() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        temp.Write("card/DCIM/first.jpg", SampleMedia.Jpeg(new DateTime(2020, 9, 8, 10, 0, 0)));
        temp.Write("card/DCIM/second.jpg", SampleMedia.Jpeg(new DateTime(2021, 5, 2, 10, 0, 0), seed: 2));
        temp.Write("archive/Gallery/old.jpg", SampleMedia.Jpeg(new DateTime(2020, 9, 8, 10, 0, 0)));
        var card = new ImportDevice(temp.At("card"), "CANON (E:)");
        var window = Show(card);
        var model = window.ViewModel;
        model.Move = true;
        await HeadlessApp.WaitUntilAsync(() => model.Devices.Count == 1, "the card");
        await HeadlessApp.CaptureAsync(window, "import-start");

        await model.ImportAsync(card, temp.At("archive"));
        Assert.Equal(AppScreen.Review, model.Screen);
        await HeadlessApp.CaptureAsync(window, "import-review");
        Assert.Contains("1 file", model.ImportNote);
        Assert.False(model.CanLookForDuplicates);

        await model.SortCommand.ExecuteAsync(null);
        await HeadlessApp.CaptureAsync(window, "import-done");
        Assert.True(File.Exists(temp.At("archive", "Gallery", "Photos", "2021", "05 May", "second.jpg")));
        Assert.Equal(2, CountPhotos(temp.At("card")));

        File.Delete(temp.At("archive", "Gallery", "Photos", "2021", "05 May", "second.jpg"));
        await model.ImportAsync(card, temp.At("archive"));
        await HeadlessApp.CaptureAsync(window, "import-nothing-new");
        Assert.True(model.HasRemovedEarlier);
        Assert.False(model.SortCommand.CanExecute(null));
        await model.IncludeRemovedCommand.ExecuteAsync(null);
        Assert.True(model.SortCommand.CanExecute(null));

        model.StartOverCommand.Execute(null);
        Assert.False(model.IsImporting);
        Assert.Equal(MainViewModel.LayoutOptions[0], model.SelectedLayout);
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task Skipped_files_show_their_reason_and_a_report_that_can_be_turned_off() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        temp.Write("Private trip/first.jpg", SampleMedia.Jpeg(new DateTime(2020, 9, 8, 10, 0, 0)));
        temp.Write("Private trip/beach.psd", "not known here"u8.ToArray());
        temp.Write("Private trip/sunset.insv", "not known either"u8.ToArray());
        var delivery = new RecordingDelivery();
        HeadlessApp.BindingProblems.Clear();
        var window = new MainWindow(() => [], delivery);
        window.Show();
        var model = window.ViewModel;
        model.VerifyPhotos = false;
        model.AddSources([temp.At("Private trip")]);
        await HeadlessApp.WaitUntilAsync(() => model.Screen == AppScreen.Review && !model.IsBusy, "the review");
        Assert.Equal(2, model.Skips.Files.Count);
        model.Skips.ToggleCommand.Execute(null);
        await HeadlessApp.CaptureAsync(window, "skipped");

        model.Skips.OpenReportCommand.Execute(null);
        await HeadlessApp.CaptureAsync(window, "skipped-report");
        Assert.Empty(delivery.Pages);
        await model.Skips.ContinueOnGitHubCommand.ExecuteAsync(null);
        await model.Skips.CopyReportCommand.ExecuteAsync(null);
        var sent = Uri.UnescapeDataString(Assert.Single(delivery.Pages).AbsoluteUri) + Assert.Single(delivery.Copies);
        Assert.Contains(".psd", sent);
        Assert.DoesNotContain("beach", sent);
        Assert.DoesNotContain("Private", sent);
        model.Skips.CloseReportCommand.Execute(null);

        await model.SortCommand.ExecuteAsync(null);
        await HeadlessApp.CaptureAsync(window, "skipped-done");
        model.OpenSettingsCommand.Execute(null);
        await HeadlessApp.CaptureAsync(window, "skipped-settings");
        window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ReportToggle").IsChecked = false;
        Assert.False(model.Skips.CanReport);
        Assert.True(model.Skips.HasAny);
        Assert.False(new ReportChoice().OffersReports);
        model.ReportChoice.OffersReports = true;
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    [Fact]
    public Task People_are_found_named_copied_and_forgotten() => app.RunAsync(async () =>
    {
        using var temp = new TempFolder();
        var faces = Path.Combine(AppContext.BaseDirectory, "Faces");
        var window = Show();
        var model = window.ViewModel;
        if (model.Ffmpeg is not { } ffmpeg)
            return;
        string man = Path.Combine(faces, "man.jpg"), woman = Path.Combine(faces, "woman.jpg");
        temp.Folder("Camera");
        File.Copy(man, temp.At("Camera", "man.jpg"));
        File.Copy(woman, temp.At("Camera", "woman.jpg"));
        await ffmpeg.RunFfmpegAsync(["-v", "error", "-i", man, "-i", woman, "-filter_complex", "hstack", temp.At("Camera", "both.jpg")], CancellationToken.None);
        await ffmpeg.RunFfmpegAsync(["-v", "error", "-loop", "1", "-t", "3", "-i", woman, "-c:v", "mpeg4", "-q:v", "3", temp.At("Camera", "walk.mp4")], CancellationToken.None);

        await model.ShowPeopleScreenCommand.ExecuteAsync(null);
        Assert.False(model.HasFaceData);
        await HeadlessApp.CaptureAsync(window, "people-empty");

        model.Sources.Add(temp.At("Camera"));
        await model.LookForFacesCommand.ExecuteAsync(null);
        Assert.Equal(AppScreen.People, model.Screen);
        Assert.Equal(["2 photos, 1 video", "2 photos"], model.People.Select(p => p.CountText));
        Assert.False(model.HasSeenOnce);
        await HeadlessApp.WaitUntilAsync(() => model.People.All(p => p.Face.Image is not null), "the faces");
        await HeadlessApp.CaptureAsync(window, "people");

        var nameBox = window.GetVisualDescendants().OfType<AutoCompleteBox>().First();
        nameBox.Text = "Deniz";
        nameBox.IsDropDownOpen = false;
        nameBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await HeadlessApp.WaitUntilAsync(() => !model.IsBusy && model.People[0].Person.Name == "Deniz", "the name");

        model.ShowPersonCommand.Execute(model.People[0]);
        await HeadlessApp.WaitUntilAsync(() => model.OpenPerson!.Tiles.All(t => t.Thumbnail.Image is not null), "the pictures");
        Assert.False(model.HasSelectedTiles);
        await HeadlessApp.CaptureAsync(window, "person");
        await model.CopyPersonCommand.ExecuteAsync(null);
        Assert.Equal(3, Directory.EnumerateFiles(Path.Combine(model.TargetRoot, "People", "Deniz")).Count());
        await model.UndoRunCommand.ExecuteAsync(null);
        Assert.False(Directory.Exists(Path.Combine(model.TargetRoot, "People", "Deniz")));

        model.OpenPerson!.Tiles.Single(t => t.IsVideo).IsSelected = true;
        Assert.Equal("Not Deniz (1)", model.TakeOutLabel);
        await model.TakeOutSelectedCommand.ExecuteAsync(null);
        Assert.Equal("2 photos", model.OpenPerson!.CountText);
        Assert.True(model.HasSeenOnce);

        model.ClosePersonCommand.Execute(null);
        model.AskToForgetFacesCommand.Execute(null);
        await HeadlessApp.CaptureAsync(window, "people-forget");
        await model.ForgetFacesCommand.ExecuteAsync(null);
        Assert.False(model.HasFaceData);
        Assert.Empty(model.People);
        Assert.Equal(4, Directory.EnumerateFiles(temp.At("Camera")).Count());
        model.LeavePeopleCommand.Execute(null);
        Assert.Equal(AppScreen.Start, model.Screen);
        window.Close();
        Assert.Empty(HeadlessApp.BindingProblems);
    });

    private sealed class RecordingDelivery : IReportDelivery
    {
        public List<Uri> Pages { get; } = [];
        public List<string> Copies { get; } = [];

        public Task<bool> OpenPageAsync(Uri page)
        {
            Pages.Add(page);
            return Task.FromResult(true);
        }

        public Task CopyAsync(string text)
        {
            Copies.Add(text);
            return Task.CompletedTask;
        }
    }

    private static MainWindow Show(params ImportDevice[] devices)
    {
        HeadlessApp.BindingProblems.Clear();
        var window = new MainWindow(() => devices);
        window.Show();
        return window;
    }

    private static int CountPhotos(string folder) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.jpg", SearchOption.AllDirectories).Count() : 0;
}
