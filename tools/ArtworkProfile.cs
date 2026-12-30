using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Library;
using MusicPlayer.Pages;
using MusicPlayer.Services;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MusicPlayer;

public partial class App
{
    internal static void UseArtworkFixture(HttpClient client) => MusicBrainz = new MusicBrainzClient(client);
}

public sealed partial class MainWindow
{
    internal ArtworkPage OpenArtworkForTest(Track track)
    {
        ContentFrame.Navigate(typeof(ArtworkPage), new ArtworkRequest(new[] { track }, false));
        return (ArtworkPage)ContentFrame.Content;
    }
}

internal static partial class ScanPlaybackProfile
{
    // Tidak ada akses jaringan. Kendalikan urutan selesainya permintaan, termasuk respons yang terlambat.
    private sealed class ArtworkHandler(byte[] first, byte[] second) : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.RequestUri.Query.Contains("pending"))
            {
                SearchStarted.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(8), token);
            }
            if (path.EndsWith("/release/", StringComparison.Ordinal))
                return new HttpResponseMessage { Content = new StringContent("""
                    {"releases":[{"id":"first","title":"First"},{"id":"slow","title":"Slow"},
                                 {"id":"missing","title":"Missing"},{"id":"second","title":"Second"}]}
                    """) };
            if (path.EndsWith("/front-250", StringComparison.Ordinal))
                return new HttpResponseMessage { Content = new ByteArrayContent(first) };
            if (path.Contains("/slow/"))
            {
                Started.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(8));
            }
            if (path.Contains("/missing/"))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return new HttpResponseMessage { Content = new ByteArrayContent(path.Contains("/second/") ? second : first) };
        }
    }

    private static async Task<byte[]> MakeArtworkAsync(uint width, uint height, byte level, bool png = false)
    {
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(png ? BitmapEncoder.PngEncoderId : BitmapEncoder.JpegEncoderId, output);
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, level);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels);
        await encoder.FlushAsync();
        output.Seek(0);
        using var bytes = new MemoryStream();
        await output.AsStreamForRead().CopyToAsync(bytes);
        return bytes.ToArray();
    }

    private static async Task VerifyArtworkAsync(MainWindow window)
    {
        var first = await MakeArtworkAsync(96, 64, 50);
        var second = await MakeArtworkAsync(80, 80, 180);
        using var handler = new ArtworkHandler(first, second);
        using var client = new HttpClient(handler);
        App.UseArtworkFixture(client);
        var db = App.Database;
        db.AddFolder(Folder.CreateSubdirectory("Catalog").FullName);
        var a = PrepareTrack(Path.Combine("Catalog", "a.wav"), 10);
        var b = PrepareTrack(Path.Combine("Catalog", "b.wav"), 10);
        var back = await MakeArtworkAsync(48, 48, 96);
        TagEditor.Write(a.FilePath, new Dictionary<string, string> { ["title"] = "Before", ["album"] = "Profile" },
            new[] { new TagPicture(TagLib.PictureType.FrontCover, "image/jpeg", first),
                new TagPicture(TagLib.PictureType.BackCover, "image/jpeg", back) });
        a = TagReader.Read(a.FilePath, FileStamp.From(new FileInfo(a.FilePath)), out string? error);
        Check(error is null && a.HasCover && a.Album == "Profile", "Could not prepare initial artwork");
        db.UpsertTracks(new[] { a, b });
        var tracks = db.GetTracksByPath(new[] { a.FilePath, b.FilePath });
        var position = TimeSpan.FromSeconds(3);
        var queue = new[] { new SessionEntry(a.FilePath, false, -1), new SessionEntry(b.FilePath, false, -1),
            new SessionEntry(a.FilePath, false, -1) };
        var session = new PlaybackSession(a.FilePath, position, new[] { b.FilePath, a.FilePath }, queue);
        var player = App.Playback;
        Check(player.RestoreSession(session, path => tracks[path]), "Could not load artwork test session");
        await WaitAsync(() => player.ScanOutput?.CurrentTime == position, "Artwork session has the wrong position");
        await WaitAsync(() => player.UpNext[0].Cover is not null && player.UpNext[2].Cover is not null, "No original thumbnails");
        var oldThumbnail = player.UpNext[0].Cover;
        var previous = window.OpenScanPage("settings");
        await WaitAsync(() => previous.IsLoaded, "No previous page");
        var page = window.OpenArtworkForTest(tracks[a.FilePath]);
        var grid = (GridView)page.FindName("ResultsGrid");
        var save = (Button)page.FindName("SaveButton");
        var ring = (ProgressRing)page.FindName("PreviewRing");
        var search = (ProgressRing)page.FindName("SearchRing");
        var caption = (TextBlock)page.FindName("PreviewCaption");
        await WaitAsync(() => page.IsLoaded && !search.IsActive, "Artwork search did not finish");
        Check(grid.Items.Count == 4, "Invalid artwork fixture: " + ((TextBlock)page.FindName("SearchStatus")).Text);
        var album = (TextBox)page.FindName("AlbumBox");
        var searchButton = (IInvokeProvider)new ButtonAutomationPeer((Button)page.FindName("SearchButton"));
        album.Text = "pending";
        searchButton.Invoke();
        await handler.SearchStarted.Task.WaitAsync(TimeSpan.FromSeconds(8));
        album.Text = "";
        searchButton.Invoke();
        await WaitAsync(() => !search.IsActive && grid.Items.Count == 0, "Clearing search left the spinner active");
        album.Text = "Profile";
        searchButton.Invoke();
        await WaitAsync(() => !search.IsActive && grid.Items.Count == 4, "Search did not recover");
        Write("Artwork edit: cancelled search and retry passed");
        await VerifyLocalChoicesAsync(page, save, ring);
        grid.SelectedIndex = 0;
        await WaitAsync(() => save.IsEnabled && !ring.IsActive, "First artwork not ready");
        grid.SelectedIndex = 1;
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Write($"Slow preview pending: Save enabled={save.IsEnabled}, busy={ring.IsActive}");
        Check(!save.IsEnabled && ring.IsActive, "Save can write the previous cover while another is loading");
        grid.SelectedIndex = 3;
        await WaitAsync(() => save.IsEnabled && !ring.IsActive && caption.Text.Contains("Second"), "New selection did not win");
        handler.Release.TrySetResult();
        grid.SelectedIndex = 2;
        await WaitAsync(() => !ring.IsActive, "Missing artwork kept the preview busy");
        Check(!save.IsEnabled && grid.SelectedItem is null, "Failed download blocked retry or enabled a stale save");
        grid.SelectedIndex = 3;
        await WaitAsync(() => save.IsEnabled && !ring.IsActive && caption.Text.Contains("Second"), "Retry failed");
        ((IInvokeProvider)new ButtonAutomationPeer(save)).Invoke();
        await WaitAsync(() => !page.IsLoaded, "Save did not return to the previous page");
        await WaitAsync(() => player.ScanOutput?.CurrentTime == position, "Artwork edit changed playback position");
        Check(CoverArt.TryRead(a.FilePath)?.SequenceEqual(second) == true && CoverArt.TryRead(b.FilePath) is null,
            "Unexpected artwork in saved files");
        var tags = TagEditor.Read(a.FilePath);
        Check(tags.Pictures.Count == 2 && tags.Pictures.Single(p => p.Type == TagLib.PictureType.BackCover).Data.SequenceEqual(back)
            && tags.Fields["title"] == "Before" && tags.Fields["album"] == "Profile", "Back cover or tags lost");
        await WaitAsync(() => player.UpNext.Where(e => e.Track.FilePath == a.FilePath)
            .All(e => e.Cover is not null && !ReferenceEquals(e.Cover, oldThumbnail)), "Stale artwork in queue");
        Write("Artwork edit: back cover and metadata preserved, both cached thumbnails replaced");

        var added = PrepareTrack(Path.Combine("Catalog", "new.wav"), 2);
        await LibraryScanState.ScanAsync(db);
        Check(db.GetTracks().Count == 3, "Added song not indexed");
        File.Move(added.FilePath, Path.Combine(Folder.FullName, "outside.wav"));
        await LibraryScanState.ScanAsync(db);
        Check(db.GetTracks().Count == 2, "Removed song still indexed");
        var after = player.CaptureSession();
        Check(after?.Current == session.Current && after.Position == position && after.Previous.SequenceEqual(session.Previous)
            && after.UpNext.SequenceEqual(queue) && !player.IsPlaying && db.GetRecentPlays().Count == 0,
            "Artwork edit changed the queue or playback state");
        Check(player.CurrentTrack!.HasCover && player.UpNext[0].Track.HasCover && player.UpNext[2].Track.HasCover,
            "Missing artwork on a duplicate queue entry");
        Write("Artwork edit: latest selection saved, current track and duplicates refreshed, position and history preserved");
    }

    private static async Task VerifyLocalChoicesAsync(ArtworkPage page, Button save, ProgressRing ring)
    {
        var shape = (RadioButtons)page.FindName("ShapeChoice");
        var size = (TextBlock)page.FindName("PreviewSize");
        string path = Path.Combine(Folder.FullName, "local.png");
        await page.PreviewFileAsync(path);
        Check(!save.IsEnabled && !ring.IsActive, "Missing file left Save enabled");
        await File.WriteAllBytesAsync(path, await MakeArtworkAsync(96, 96, 40, png: true));
        await page.PreviewFileAsync(path);
        Check(save.IsEnabled && size.Text.StartsWith("96 × 96 px · PNG", StringComparison.Ordinal), "Valid PNG rejected");
        // Header JPEG lolos pemeriksaan jenis file, tetapi gambarnya terpotong.
        await File.WriteAllBytesAsync(path, new byte[] { 0xff, 0xd8, 0xff, 0xe0, 0x00, 0x10 });
        await page.PreviewFileAsync(path);
        Check(!save.IsEnabled && !ring.IsActive && !page.HasUnsavedChanges, "Corrupt image accepted");
        // Ekstensi sengaja berbeda untuk memastikan format hasil mengikuti isi gambar.
        await File.WriteAllBytesAsync(path, await MakeArtworkAsync(320, 160, 25));
        await page.PreviewFileAsync(path);
        Check(save.IsEnabled && page.HasUnsavedChanges, "Valid file not accepted after a failure");
        await WaitAsync(() => shape.IsLoaded && shape.ActualHeight > 0 && shape.SelectedIndex == 0,
            "Shape options never became available");
        Check(size.Text.StartsWith("320 × 160 px · JPEG", StringComparison.Ordinal), "Bad original preview: " + size.Text);
        shape.SelectedIndex = (int)CoverShape.Crop;
        Check(!ring.IsActive || !save.IsEnabled, "Save enabled during Crop");
        shape.SelectedIndex = (int)CoverShape.Fit;
        Check(!ring.IsActive || !save.IsEnabled, "Save enabled during Fit");
        await WaitAsync(() => !ring.IsActive && save.IsEnabled && !size.Text.Contains("320 × 160"),
            "Shape change was not applied");
        Check(size.Text.StartsWith("320 × 320 px · JPEG", StringComparison.Ordinal) &&
            shape.SelectedIndex == (int)CoverShape.Fit, "Latest preview does not match Fit: " + size.Text);
        Write("Artwork edit: missing file, PNG, truncated JPEG, retry and fast Crop/Fit passed");
    }
}
