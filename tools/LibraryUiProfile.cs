using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Pages;
using MusicPlayer.ViewModels;
using Windows.Foundation;

namespace MusicPlayer;

public sealed partial class MainWindow
{
    internal int RebuildPlaylistNavigation()
    {
        RefreshPlaylistItems();
        return NavView.MenuItems.OfType<NavigationViewItem>()
            .Count(item => item.Tag is string tag && tag.StartsWith(PlaylistTagPrefix, StringComparison.Ordinal));
    }
}

internal static partial class ScanPlaybackProfile
{
    // Sama seperti klik kanan satu lagu, memakai database, XAML dan flyout aplikasi.
    // Hanya data uji lokal. Pisahkan biaya pembuatan menu dari waktu sampai Opened.
    private static async Task VerifyLibraryUiAsync(MainWindow window)
    {
        bool smart = Environment.GetCommandLineArgs().Contains("--smart");
        bool quality = Environment.GetCommandLineArgs().Contains("--quality");
        int size = quality && Environment.GetCommandLineArgs().Contains("--small") ? 1_000 : 10_000;
        var db = App.Database;
        var tracks = await Task.Run(() =>
        {
            string root = Folder.CreateSubdirectory("Catalog").FullName;
            db.AddFolder(root);
            var songs = Enumerable.Range(0, size).Select(i => new Track
            {
                FilePath = Path.Combine(root, $"song{i}.flac"), FolderPath = root, Title = $"Song {i}",
                Artist = $"Artist {i % 100}", Album = $"Album {i / 10}", Genre = $"Genre {i % 20}",
                Duration = TimeSpan.FromMinutes(4), Codec = "FLAC", BitsPerSample = 24, SampleRate = 96000
            }).ToArray();
            db.UpsertTracks(songs);
            if (quality)
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db.DatabasePath }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO quality_reports(path, file_size, modified_utc, analyzer_version, sample_rate,
                        container_bits, is_float, effective_bits, cutoff_hz, verdict, source_rate, spectrum, analyzed_utc)
                    SELECT path, file_size, modified_utc, $version, sample_rate, bits_per_sample, 0, 24, NULL,
                        CASE WHEN id % 10 = 0 THEN $suspect ELSE $normal END, NULL, zeroblob(600), $now FROM tracks
                    """;
                command.Parameters.AddWithValue("$version", QualityAnalyzer.Version);
                command.Parameters.AddWithValue("$suspect", (int)SourceVerdict.Upsampled);
                command.Parameters.AddWithValue("$normal", (int)SourceVerdict.Genuine);
                command.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
                command.ExecuteNonQuery();
                return songs;
            }
            for (int i = 0; i < 30; i++)
                db.CreatePlaylistWithTracks($"List {i}", songs.Skip(i * 50).Take(50).Select(t => t.FilePath).ToArray(), DateTime.UtcNow);
            if (smart)
            {
                for (int i = 0; i < 20; i++)
                    db.CreateSmartPlaylist($"Smart {i}", new SmartPlaylistRules(true,
                        new[] { new SmartRule(SmartField.Genre, SmartOperator.Is, $"Genre {i}") }), DateTime.UtcNow);
            }
            return songs;
        });

        if (quality)
        {
            await VerifyQualityUiAsync(window, tracks);
            return;
        }

        var sidebar = new List<double>();
        var build = new List<double>();
        var opened = new List<double>();
        var bytes = new List<long>();
        for (int i = 0; i < 13; i++)
        {
            long start = Stopwatch.GetTimestamp();
            int count = window.RebuildPlaylistNavigation();
            sidebar.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Check(count == (smart ? 50 : 30), "Wrong sidebar count");
            await Task.Yield();

            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            long before = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
            var menu = TrackMenu.CreateForTrack(tracks, 0);
            build.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            bytes.Add(GC.GetAllocatedBytesForCurrentThread() - before);
            menu.Opened += (_, _) =>
            {
                opened.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                ready.TrySetResult();
            };
            menu.Closed += (_, _) => closed.TrySetResult();
            menu.ShowAt(window.Content, new Point(250, 150));
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var items = menu.Items.OfType<MenuFlyoutSubItem>().Single().Items.OfType<MenuFlyoutItem>().ToList();
            Check(items.Count == 31 && items.Skip(1).All(item => item.Text.StartsWith("List ", StringComparison.Ordinal)),
                "Wrong Add to Playlist targets");
            menu.Hide();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }

        Write($"Library UI: {tracks.Length} tracks, 30 playlists, {(smart ? 20 : 0)} smart. First and median of 11 after 2 warmups");
        Write($"Sidebar ms {sidebar[0]:F2} / {sidebar.Skip(2).Order().ElementAt(5):F2}");
        Write($"Menu build ms {build[0]:F2} / {build.Skip(2).Order().ElementAt(5):F2}, bytes {bytes.Skip(2).Order().ElementAt(5)}");
        Write($"Menu Opened ms {opened[0]:F2} / {opened.Skip(2).Order().ElementAt(5):F2}");
    }

    private static async Task VerifyQualityUiAsync(MainWindow window, Track[] tracks)
    {
        for (int visit = 1; visit <= 2; visit++)
        {
            long start = Stopwatch.GetTimestamp();
            var page = (QualityPage)window.OpenScanPage("quality");
            var list = (ListView)page.FindName("QualityList");
            await WaitAsync(() => page.IsLoaded && list.Items.Count == tracks.Length / 10, "Wrong suspicious count");
            Write($"Quality {tracks.Length} visit {visit}: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms, {list.Items.Count} suspicious");
            start = Stopwatch.GetTimestamp();
            ((SelectorBar)page.FindName("FilterTabs")).SelectedItem = (SelectorBarItem)page.FindName("AllTab");
            await WaitAsync(() => list.Items.Count == tracks.Length, "Wrong total after filter change");
            Write($"Quality {tracks.Length} all: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
            Check(list.Items.OfType<QualityRow>().All(r => r.Report.Spectrum.Count == 0), "Rows hold spectrum data");
            list.SelectedIndex = 0;
            Check(((FrameworkElement)page.FindName("DetailPanel")).Visibility == Visibility.Visible, "Missing report detail");
            var other = window.OpenScanPage("settings");
            await WaitAsync(() => other.IsLoaded, "Could not leave Quality Check");
        }

        // Lacak objek, bukan perkiraan RAM dari working set. Jangan pertahankan referensi kuat dalam profil.
        var references = ReadSpectra(tracks);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int alive = references.Count(r => r.TryGetTarget(out _));
        Write($"Quality {tracks.Length}: {alive} full reports retained after reading all spectra");
        Check(alive <= 1, "The spectrum cache is growing with the library");
        Check(App.QualityChecks.Cached(tracks[0])?.Spectrum.Count == 300, "Could not read the first chart again");
        await VerifyQualityScanAsync(window, tracks);
    }

    // Lewati jalur pemutaran. Dua WAV hening ini dibaca decoder yang sama dengan Quality Check biasa.
    private static async Task VerifyQualityScanAsync(MainWindow window, Track[] tracks)
    {
        var checks = App.QualityChecks;
        var waves = new[] { PrepareTrack(Path.Combine("Catalog", "quality-a.wav"), 2),
            PrepareTrack(Path.Combine("Catalog", "quality-b.wav"), 2) };
        App.Database.UpsertTracks(waves);
        Check(App.Database.GetTracksWithoutQualityReport().Count == waves.Length, "Test WAVs not in the library");
        var page = (QualityPage)window.OpenScanPage("quality");

        void StopAfterFirst(object? sender, (Track Track, QualityReport Report) song) => checks.StopScan();
        checks.Checked += StopAfterFirst;
        try
        {
            await checks.ScanLibraryAsync();
        }
        finally
        {
            checks.Checked -= StopAfterFirst;
        }
        Check(!checks.IsScanning && checks.ScanTotal == 2 && checks.ScanDone == 1 && checks.ScanFailed == 0,
            $"Stop failed: {checks.ScanDone}/{checks.ScanTotal}, {checks.ScanFailed} unreadable");
        Check(App.Database.GetTracksWithoutQualityReport().Count == 1, "First report not persisted");
        await ShowCheckedAsync(page, tracks.Length + 1);
        var other = window.OpenScanPage("settings");
        var resume = checks.ScanLibraryAsync();
        await WaitAsync(() => other.IsLoaded, "Failed to navigate away during scan");
        await resume;
        Check(!checks.IsScanning && checks.ScanTotal == 1 && checks.ScanDone == 1 && checks.ScanFailed == 0, "Resume failed");

        page = (QualityPage)window.OpenScanPage("quality");
        var list = await ShowCheckedAsync(page, tracks.Length + 2);
        list.SelectedItem = list.Items.OfType<QualityRow>().Single(r => r.Track.FilePath == waves[0].FilePath);
        await checks.AnalyzeAsync(waves[0]);
        Check(list.Items.Count == tracks.Length + 2 && list.SelectedItem is QualityRow selected
            && selected.Track.FilePath == waves[0].FilePath && selected.Report.Spectrum.Count == 0,
            "Re-check lost selection, retained spectrum or duplicated a row");
        Check(((TextBlock)page.FindName("ScanText")).Text == "All lossless songs are checked.", "Unexpected pending songs");
        Write("Quality: Stop, resume, navigation, selected re-check and live counts passed");

        App.Database.DeleteTracks(new[] { tracks[0].FilePath });
        App.TagEdits.MarkLibraryChanged();
        await WaitAsync(() => list.Items.Count == tracks.Length + 1, "Removed track still listed");
        Check(list.SelectedItem is QualityRow retained && retained.Track.FilePath == waves[0].FilePath,
            "Selection lost after removing another track");
        App.Database.UpsertTracks(new[] { tracks[0] });
        App.TagEdits.MarkLibraryChanged();
        await WaitAsync(() => list.Items.Count == tracks.Length + 2, "Restored track not listed");
        App.Database.UpsertTracks(new[] { waves[0] with { FileSize = waves[0].FileSize + 1 } });
        App.TagEdits.MarkLibraryChanged();
        await WaitAsync(() => list.Items.Count == tracks.Length + 1, "Stale result still listed");
        Check(list.SelectedItem is null && ((FrameworkElement)page.FindName("DetailPanel")).Visibility == Visibility.Collapsed,
            "Selection still shows an invalid report");
        Write("Quality: removing, restoring and invalidating reports in an open view passed");
    }

    private static async Task<ListView> ShowCheckedAsync(QualityPage page, int expected)
    {
        var list = (ListView)page.FindName("QualityList");
        var tabs = (SelectorBar)page.FindName("FilterTabs");
        await WaitAsync(() => page.IsLoaded && list.Items.Count > 0, "Quality page did not load");
        tabs.SelectedItem = (SelectorBarItem)page.FindName("AllTab");
        await WaitAsync(() => list.Items.Count == expected,
            $"Expected {expected} rows, found {list.Items.Count}, {((TextBlock)page.FindName("SummaryText")).Text}");
        return list;
    }

    private static List<WeakReference<QualityReport>> ReadSpectra(Track[] tracks)
    {
        var results = new List<WeakReference<QualityReport>>(tracks.Length);
        foreach (var track in tracks)
        {
            var report = App.QualityChecks.Cached(track);
            Check(report?.Spectrum.Count == 300, "Missing stored spectrum");
            results.Add(new WeakReference<QualityReport>(report!));
        }
        return results;
    }
}
