using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Audio;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Pages;
using MusicPlayer.Services;
using NAudio.Wave;

namespace MusicPlayer;

// Hanya untuk build profil ScanPlayback (termasuk Release dengan ProfileScanPlayback=true).
public sealed partial class MainWindow
{
    internal Page OpenScanPage(string tag)
    {
        ShowSection(tag);
        return (Page)ContentFrame.Content;
    }
}

internal static partial class ScanPlaybackProfile
{
    private const int Files = 4000;
    private static readonly bool RepeatScans = Array.IndexOf(Environment.GetCommandLineArgs(), "--repeat-scans") >= 0;
    private static readonly bool GaplessScan = Array.IndexOf(Environment.GetCommandLineArgs(), "--gapless-scan") >= 0;
    internal static readonly DirectoryInfo Folder = Directory.CreateTempSubdirectory("AppMus-ScanPlayback-");
    private static readonly string Log = Path.Combine(AppContext.BaseDirectory, "scan-playback.log");

    internal static async Task RunAsync(MainWindow window)
    {
        try
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--library-navigation") >= 0)
            {
                File.WriteAllText(Log, $"Process {Environment.ProcessId}, library navigation{Environment.NewLine}");
                await VerifyLibraryNavigationAsync(window);
                Write("PASS");
                return;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--search-navigation") >= 0)
            {
                File.WriteAllText(Log, $"Process {Environment.ProcessId}, search navigation{Environment.NewLine}");
                await VerifySearchNavigationAsync(window);
                Write("PASS");
                return;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--queue-playlist") >= 0)
            {
                File.WriteAllText(Log, $"Process {Environment.ProcessId}, queue playlist{Environment.NewLine}");
                await VerifyQueuePlaylistAsync(window);
                Write("PASS");
                return;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--queue-undo") >= 0)
            {
                File.WriteAllText(Log, $"Process {Environment.ProcessId}, queue undo{Environment.NewLine}");
                await VerifyQueueUndoAsync(window);
                Write("PASS");
                return;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--queue-actions") >= 0)
            {
                File.WriteAllText(Log, $"Process {Environment.ProcessId}, queue actions{Environment.NewLine}");
                await VerifyQueueActionsAsync(window);
                Write("PASS");
                return;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--artwork-edit") >= 0)
            {
                File.WriteAllText(Log, $"Process {Environment.ProcessId}, artwork edit{Environment.NewLine}");
                await VerifyArtworkAsync(window);
                Write("PASS");
                return;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--library-ui") >= 0)
            {
                File.WriteAllText(Log, $"Process {Environment.ProcessId}, library UI{Environment.NewLine}");
                await VerifyLibraryUiAsync(window);
                Write("PASS");
                return;
            }
            bool offlineSession = Array.IndexOf(Environment.GetCommandLineArgs(), "--offline-session") >= 0;
            bool largeSession = Array.IndexOf(Environment.GetCommandLineArgs(), "--large-session") >= 0;
            File.WriteAllText(Log, $"Process {Environment.ProcessId}, {(offlineSession ? 2 : Files)} files{Environment.NewLine}");
            window.Title = offlineSession ? "AppMus · Offline session test" : "AppMus · Scan playback test";
            Check(!GaplessScan || !RepeatScans, "Use --gapless-scan and --repeat-scans separately");
            if (largeSession)
            {
                Check(!offlineSession && !GaplessScan && !RepeatScans, "Use --large-session separately");
                await VerifyLargeSessionAsync();
                Write("PASS");
                return;
            }
            if (offlineSession)
            {
                Check(!GaplessScan && !RepeatScans, "Use --offline-session separately");
                await VerifyOfflineSessionAsync();
                Write("PASS");
                return;
            }
            var tracks = await Task.Run(Prepare);
            Check(!App.Playback.UseExclusiveMode, "Shared mode required");
            App.Playback.PlayQueue(tracks, 0);
            await WaitAsync(() => App.Playback.IsPlaying && App.Playback.Position.TotalSeconds >= 0.5,
                "Playback did not start");

            var settings = (SettingsPage)window.OpenScanPage("settings");
            await WaitAsync(() => settings.IsLoaded, "Settings did not load");
            VerifyControls(settings, false);
            await ScanDuringPlaybackAsync(window, settings);
            if (GaplessScan)
            {
                await WaitAsync(() => App.Playback.CurrentTrack?.FilePath == tracks[1].FilePath,
                    "Playback queue did not advance to the second track");
                var position = App.Playback.Position;
                await WaitAsync(() => App.Playback.IsPlaying && App.Playback.Position > position,
                    "Second track stalled");
                Write("Gapless: second track playing");
            }
            Check(App.Database.CountTracks() == Files, "Wrong number of tracks");
            Write("PASS");
        }
        catch (Exception ex)
        {
            Environment.ExitCode = 1;
            Write($"FAIL {ex}");
        }
        finally
        {
            if (LibraryScanState.IsRunning)
                await LibraryScanState.ScanAsync(App.Database);
            window.Close();
        }
    }

    private static async Task VerifyLargeSessionAsync()
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        string path = Path.Combine(Folder.FullName, "large.json");
        string library = Folder.CreateSubdirectory("Library").FullName;
        string song = Path.Combine(library, "library.wav");
        string outside = Folder.CreateSubdirectory("External").FullName;
        var files = Enumerable.Range(1, Files - 1).Select(i => Path.Combine(outside, $"{i:D5}.wav")).ToArray();
        var position = TimeSpan.FromSeconds(2);
        var expected = files.Skip(2).Append(files[1]).Append(song)
            .Select((file, i) => new SessionEntry(file, file == song, Files - 3 - i)).ToArray();
        await Task.Run(() =>
        {
            WriteSilence(song, 8000, 800);
            App.Database.AddFolder(library);
            new LibraryScanner(App.Database).Scan();
            foreach (string file in files)
                WriteSilence(file, 8000, file == files[1] ? 40000 : 800);
            string missing = Path.Combine(outside, "missing.wav");
            var saved = new PlaybackSession(files[1], position, new[] { song, files[0] },
                expected.Prepend(new SessionEntry(missing, false, -1)).ToArray())
            {
                ExternalPaths = files.Append(missing).Append(song).ToArray()
            };
            PlaybackSessionFile.Save(path, saved);
        });

        for (int i = 1; i <= 3; i++)
        {
            using var player = new PlaybackService(dispatcher, App.Database);
            var sessions = new SessionService(player, path, dispatcher);
            var watch = Stopwatch.StartNew();
            await sessions.StartAsync(App.Database);
            watch.Stop();
            await WaitAsync(() => player.ScanOutput?.CurrentTime == position, "Wrong large session position");
            Check(!player.IsPlaying && player.ScanOutput!.IsPaused, "Large restore started playback");
            Check(player.UpNext.All(e => e.Track.SampleRate == 8000) && player.UpNext[^1].Track.Id > 0,
                "Missing metadata or lost library track");
            Check(!player.CanUndoQueue, "Undo unexpectedly persisted across sessions");
            if (i == 1)
            {
                player.ClearQueue();
                Check(player.CanUndoQueue && player.UpNext.Count == 0, "Large clear cannot be undone");
                var undo = Stopwatch.StartNew();
                player.UndoQueue();
                undo.Stop();
                Check(!player.CanUndoQueue && !player.IsPlaying && player.ScanOutput!.CurrentTime == position,
                    "Large Undo changed playback");
                Write($"Large Undo: {player.UpNext.Count} entries in {undo.Elapsed.TotalMilliseconds:F1} ms");
            }
            sessions.SaveNow();
            var actual = PlaybackSessionFile.Load(path)!;
            Check(actual.Current == files[1] && actual.Position == position && actual.Previous.SequenceEqual(new[] { song, files[0] })
                && actual.ExternalPaths.SequenceEqual(files) && actual.UpNext.SequenceEqual(expected), "Large queue changed");
            Write($"Large {i}: {watch.Elapsed.TotalMilliseconds:F1} ms, paused, queue {actual.UpNext.Count}");
        }

        // Aktivasi kedua tiba di thread lain sebelum jendela menerima permintaan dari Explorer.
        using (var player = new PlaybackService(dispatcher, App.Database))
        {
            player.SelectOutputDevice(Guid.NewGuid().ToString(), "Offline test");
            var activation = new FileActivation();
            var sessions = new SessionService(player, path, dispatcher);
            var restoring = sessions.StartAsync(App.Database, restoreToken: activation.RestoreToken);
            Check(!restoring.IsCompleted, "Expected an in-flight external restore");
            await Task.Run(() => activation.Redirect(new[] { files[0] }));
            await restoring;
            Check(player.CurrentTrack is null && player.UpNext.Count == 0, "Superseded session was applied");
            var selected = activation.Attach(Array.Empty<string>(), _ => throw new InvalidOperationException());
            var opener = new FileOpener(App.Database, player);
            await opener.OpenAsync(selected);
            sessions.SaveNow();
            var saved = PlaybackSessionFile.Load(path);
            Check(saved?.Current == files[0] && saved.Position == TimeSpan.Zero && saved.UpNext.Count == 0,
                "Redirected file did not replace the old session");
            Write("Redirect during restore: new file at zero, no old queue");

            // Begitu jendela siap, pembacaan folder yang lambat tidak boleh menimpa pilihan berikutnya.
            var openingFolder = opener.OpenAsync(new[] { outside });
            var obsoleteAdd = opener.OpenAsync(new[] { files[4] }, addToQueue: true);
            var openingSingle = opener.OpenAsync(new[] { song });
            var firstAdd = opener.OpenAsync(new[] { files[1] }, addToQueue: true);
            var secondAdd = opener.OpenAsync(new[] { files[0] }, addToQueue: true);
            await Task.WhenAll(openingFolder, obsoleteAdd, openingSingle, firstAdd, secondAdd);
            Check(player.CurrentTrack?.FilePath == song && player.UpNext.Select(e => e.Track.FilePath)
                .SequenceEqual(new[] { files[1], files[0] }), "Wrong selection or queue after overlapping opens");
            Write("Overlapping opens: latest selection retained, two additions in order");
        }
        Check(App.Database.CountTracks() == 1 && App.Database.GetRecentPlays().Count == 0, "Library or history changed");
    }

    private static async Task VerifyOfflineSessionAsync()
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        string sessionFile = Path.Combine(Folder.FullName, "offline.json");
        string root = Folder.CreateSubdirectory("Drive").FullName;
        string offline = Path.Combine(Folder.FullName, "Disconnected");
        string file = Path.Combine(root, "test.wav");
        string other = Path.Combine(root, "other.wav");
        WriteSilence(file, 8000, 240 * 8000);
        WriteSilence(other, 8000, 5 * 8000);
        App.Database.AddFolder(root);
        new LibraryScanner(App.Database).Scan();
        Check(App.Database.CountTracks() == 2, "Missing test tracks");
        var saved = new PlaybackSession(file, TimeSpan.FromSeconds(222), new[] { other },
            new[] { new SessionEntry(other, false, 1), new SessionEntry(other, false, 0), new SessionEntry(file, true, -1) });
        PlaybackSessionFile.Save(sessionFile, saved);
        Directory.Move(root, offline);
        var scan = new LibraryScanner(App.Database).Scan();
        Check(scan.UnavailableFolders.Count == 1 && App.Database.CountTracks() == 2, "Offline scan lost tracks");

        void VerifySaved(SessionService sessions, TimeSpan expected)
        {
            sessions.SaveNow();
            var actual = PlaybackSessionFile.Load(sessionFile);
            Check(actual?.Current == file && actual.Previous.SequenceEqual(saved.Previous)
                && actual.UpNext.SequenceEqual(saved.UpNext), "Queue changed");
            Check(actual!.Position == expected, $"Saved position {actual.Position}, expected {expected}");
        }

        var advanced = saved.Position + TimeSpan.FromMilliseconds(100);
        for (int i = 1; i <= 2; i++)
        {
            using var player = new PlaybackService(dispatcher, App.Database);
            // Endpoint fiktif agar uji ini juga bisa berjalan ketika DAC dipakai aplikasi lain.
            player.SelectOutputDevice(Guid.NewGuid().ToString(), "Offline test");
            var sessions = new SessionService(player, sessionFile, dispatcher);
            await sessions.StartAsync(App.Database);
            Write($"Offline {i}: {player.Position}, queue {player.UpNext.Count}");
            Check(!player.IsPlaying && player.ScanOutput is null, "Unexpected playback during restore");
            VerifySaved(sessions, saved.Position);
            Check(player.PositionSeconds == 222 && player.DurationSeconds == 240, "Wrong offline timeline");
            player.TogglePlayPause();
            VerifySaved(sessions, saved.Position);
            if (i == 1)
            {
                player.Previous();
                Check(player.Position == TimeSpan.Zero && player.CurrentTrack?.FilePath == file, "Previous lost current track");
                player.SeekTo(saved.Position);
                VerifySaved(sessions, saved.Position);
                continue;
            }

            Directory.Move(offline, root);
            player.TogglePlayPause();
            await WaitAsync(() => player.ScanOutput?.CurrentTime == saved.Position, "Retry did not restore decoder position");
            Check(!player.IsPlaying, "Output device should still be unavailable");
            VerifySaved(sessions, saved.Position);
            Write($"Reconnected: {player.Position}, queue {player.UpNext.Count}");

            // Baca 100 ms langsung dari provider tanpa mengirim audio ke perangkat.
            var output = player.ScanOutput!;
            var buffer = new byte[output.WaveFormat.AverageBytesPerSecond / 10];
            output.IsPaused = false;
            int read = output.Read(buffer);
            output.IsPaused = true;
            Check(read == buffer.Length && player.Position == advanced,
                $"PCM did not advance from the saved position: {player.Position}");
            VerifySaved(sessions, advanced);
            Write($"PCM: {player.Position}");
        }

        // Folder sudah kembali sebelum aplikasi dibuka. Posisi terbaru dipulihkan dalam keadaan pause.
        using (var player = new PlaybackService(dispatcher, App.Database))
        {
            var sessions = new SessionService(player, sessionFile, dispatcher);
            await sessions.StartAsync(App.Database);
            await WaitAsync(() => player.ScanOutput?.CurrentTime == advanced, "Online restore lost updated position");
            Check(!player.IsPlaying && player.ScanOutput!.IsPaused, "Online restore started playback");
            VerifySaved(sessions, advanced);
            Write($"Online restart: {player.Position}, paused");
        }

        // Pilihan baru saat file lama belum tersedia tidak boleh mewarisi posisi itu.
        string external = Path.Combine(Folder.FullName, "unavailable.wav");
        File.Move(file, external);
        using (var player = new PlaybackService(dispatcher, App.Database))
        {
            player.SelectOutputDevice(Guid.NewGuid().ToString(), "Offline test");
            var sessions = new SessionService(player, sessionFile, dispatcher);
            await sessions.StartAsync(App.Database);
            Check(player.Position == advanced && player.ScanOutput is null, "Expected an offline session");
            player.PlayNow(player.UpNext[0].Track);
            sessions.SaveNow();
            var changed = PlaybackSessionFile.Load(sessionFile);
            Check(changed?.Current == other && changed.Position == TimeSpan.Zero, "Stale position on new track");
            Write($"New track: {player.Position}");
        }

        // Folder tersedia dan scan memastikan lagu pertama sudah keluar dari database.
        // Satu dari dua baris duplikat menjadi lagu sekarang. Buka ulang agar tidak maju dua kali.
        var rescan = new LibraryScanner(App.Database).Scan();
        Check(rescan.Removed == 1 && App.Database.CountTracks() == 1, "Expected one removed track");
        PlaybackSessionFile.Save(sessionFile, saved);
        for (int i = 1; i <= 2; i++)
        {
            using var player = new PlaybackService(dispatcher, App.Database);
            var sessions = new SessionService(player, sessionFile, dispatcher);
            await sessions.StartAsync(App.Database);
            Check(player.CurrentTrack?.FilePath == other, "Missing current track discarded Playing Next");
            Check(!player.IsPlaying && player.ScanOutput is { IsPaused: true } && player.Position == TimeSpan.Zero,
                "Replacement track must start paused at zero");
            sessions.SaveNow();
            var actual = PlaybackSessionFile.Load(sessionFile);
            Check(actual?.Current == other && actual.Position == TimeSpan.Zero
                && actual.Previous.SequenceEqual(saved.Previous) && actual.UpNext.Count == 1
                && actual.UpNext[0] == saved.UpNext[1], "Wrong queue after replacing missing track");
            Write($"Removed track, restore {i}: {player.Position}, paused, queue {player.UpNext.Count}");
        }
        await VerifyExternalSessionAsync(dispatcher, external, other);
        Check(App.Database.GetRecentPlays().Count == 0, "Unexpected play history");
    }

    private static async Task VerifyExternalSessionAsync(DispatcherQueue dispatcher, string external, string inLibrary)
    {
        string path = Path.Combine(Folder.FullName, "external.json");
        var position = TimeSpan.FromSeconds(42);
        PlaybackSessionFile.Save(path, new PlaybackSession(inLibrary, TimeSpan.Zero,
            Array.Empty<string>(), Array.Empty<SessionEntry>()));
        using (var player = new PlaybackService(dispatcher, App.Database))
        {
            player.SelectOutputDevice(Guid.NewGuid().ToString(), "Offline test");
            var sessions = new SessionService(player, path, dispatcher);
            // Aktivasi Explorer mengutamakan file baru. Drop berikutnya menambah Playing Next.
            await sessions.StartAsync(App.Database, restore: false);
            Check(player.CurrentTrack is null, "Explicit open restored the previous session");
            var opener = new FileOpener(App.Database, player);
            await opener.OpenAsync(new[] { external });
            player.SeekTo(position);
            await opener.OpenAsync(new[] { inLibrary }, addToQueue: true);
            await opener.OpenAsync(new[] { external }, addToQueue: true);
            sessions.SaveNow();
            var saved = PlaybackSessionFile.Load(path);
            Check(saved?.ExternalPaths.Count == 1 && saved.ExternalPaths[0] == external,
                "Expected one marker for the external file");
        }

        using (var player = new PlaybackService(dispatcher, App.Database))
        {
            var sessions = new SessionService(player, path, dispatcher);
            await sessions.StartAsync(App.Database);
            Check(player.CurrentTrack?.FilePath == external, "External current track was lost");
            await WaitAsync(() => player.ScanOutput?.CurrentTime == position, "Wrong external position");
            Check(!player.IsPlaying && player.UpNext.Count == 2 && player.UpNext[0].Track.FilePath == inLibrary
                && player.UpNext[1].Track.FilePath == external, "Mixed queue changed");
            await VerifyOutsideLibraryDialogAsync(player.CurrentTrack!, player.UpNext[0].Track);
            var edits = new TagEditService(App.Database, player, _ => { }, () => { }, CoverFitter.FitAsync);
            var edit = await edits.SaveAsync(new[] { external }, new Dictionary<string, string> { ["title"] = "Edited" }, null);
            Check(edit.Saved.Count == 1 && player.CurrentTrack?.Title == "Edited" && player.UpNext[1].Track.Title == "Edited",
                "External tag edit did not reach both entries");
            await WaitAsync(() => player.ScanOutput?.CurrentTime == position, "Edit lost external position");
            var cover = new TagPicture(TagLib.PictureType.FrontCover, "image/jpeg", await MakeArtworkAsync(72, 72, 128));
            var artwork = await edits.SaveAsync(new[] { external }, new Dictionary<string, string>(), new[] { cover }, frontCoverOnly: true);
            Check(artwork.Saved.Count == 1 && player.CurrentTrack!.HasCover && player.UpNext[1].Track.HasCover,
                "External artwork edit did not reach both entries");
            await WaitAsync(() => player.ScanOutput?.CurrentTime == position, "Artwork edit lost external position");
            sessions.SaveNow();
            Write($"External: {player.Position}, paused, queue {player.UpNext.Count}");
        }

        for (int i = 1; i <= 2; i++)
        {
            using var player = new PlaybackService(dispatcher, App.Database);
            var sessions = new SessionService(player, path, dispatcher);
            await sessions.StartAsync(App.Database);
            Check(player.CurrentTrack is { Title: "Edited", HasCover: true } && player.UpNext.Count == 2
                && player.UpNext[1].Track is { Title: "Edited", HasCover: true },
                "External marker lost after editing");
            await WaitAsync(() => player.ScanOutput?.CurrentTime == position, "Wrong position after editing");
            Check(!player.IsPlaying, "Restored external track started playing");
            sessions.SaveNow();
            Write($"Edited external, restore {i}: {player.Position}, paused, queue {player.UpNext.Count}");
        }

        string damaged = Path.Combine(Folder.FullName, "damaged.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json["current"] = null;
        json["positionMs"] = long.MaxValue;
        json["upNext"]!.AsArray().Insert(0, null);
        File.WriteAllText(damaged, json.ToJsonString());
        using (var player = new PlaybackService(dispatcher, App.Database))
        {
            await new SessionService(player, damaged, dispatcher).StartAsync(App.Database);
            Check(player.CurrentTrack?.FilePath == inLibrary && player.Position == TimeSpan.Zero
                && !player.IsPlaying && player.UpNext.Count == 1, "Invalid session blocked valid queue entries");
            Write("Damaged session: restored next track at zero, paused, queue 1");
        }

        string importFolder = Folder.CreateSubdirectory("Selected").FullName;
        string renamed = Path.Combine(importFolder, "renamed.wav");
        File.Move(external, renamed);
        using (var player = new PlaybackService(dispatcher, App.Database))
        {
            var sessions = new SessionService(player, path, dispatcher);
            await sessions.StartAsync(App.Database);
            Check(player.CurrentTrack?.FilePath == inLibrary && player.Position == TimeSpan.Zero
                && !player.IsPlaying && player.UpNext.Count == 0, "Missing external track blocked Playing Next");
            sessions.SaveNow();
            Check(PlaybackSessionFile.Load(path)?.ExternalPaths.Count == 0, "Stale external marker");
            Write("External missing: restored library track at zero");
        }
        Check(App.Database.CountTracks() == 1, "External track was added to library");

        // Masukkan hasil pemilihan folder langsung agar profil tidak membuka picker Windows.
        var selection = AudioFiles.ToTracks(App.Database, new[] { renamed, inLibrary, renamed });
        var missing = App.Database.MissingTrackPaths(selection.Select(t => t.FilePath));
        Check(missing.Count == 2 && await PlaylistFiles.ImportSelectionFolderAsync(importFolder, missing),
            "Selected folder was not imported");
        Check(App.Database.CountTracks() == 2, "Scan missed the selected song");
        long id = App.Playlists.Create("Imported");
        await TrackMenu.AddToPlaylistAsync(App.Playlists.Find(id)!, selection);
        Check(App.Playlists.GetEntries(id).Select(e => e.Track.FilePath).SequenceEqual(selection.Select(t => t.FilePath)),
            "Imported selection lost its order or duplicate");
        Check(await TrackMenu.SetFavouriteAsync(selection[0], true)
            && App.Database.GetFavouriteTracks().Single().FilePath == renamed, "Imported favourite was not visible");
        Write("Selected folder: visible favourite and 3 playlist entries in order");
    }

    private static async Task VerifyOutsideLibraryDialogAsync(Track outside, Track inside)
    {
        static async Task CancelAsync(Task pending, string count)
        {
            ContentDialog? Dialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(App.MainWindow.Content.XamlRoot)
                .Select(p => p.Child).OfType<ContentDialog>().FirstOrDefault();
            await WaitAsync(() => pending.IsCompleted || Dialog() is { IsLoaded: true }, "No outside-library dialog");
            var dialog = Dialog() ?? throw new InvalidOperationException("Selection was not checked");
            bool correct = dialog.Content is TextBlock text && text.Text.StartsWith(count, StringComparison.Ordinal)
                && dialog.PrimaryButtonText.Contains("M3U") && dialog.SecondaryButtonText.Contains("Folder");
            dialog.Hide();
            await pending;
            Check(correct, "Wrong outside-library choices");
        }

        var playlist = TrackMenu.CreatePlaylistAsync(new[] { outside, inside, outside }, "Mix");
        await CancelAsync(playlist, "2 of 3");
        var favourite = TrackMenu.SetFavouriteAsync(outside, true);
        await CancelAsync(favourite, "1 song");
        Check(await playlist is null && !await favourite && App.Playlists.GetAll().Count == 0
            && !App.Favourites.IsFavourite(outside), "Cancel changed playlists or favourites");
        Write("Outside library: cancelled mixed playlist and favourite, no changes");
    }

    private static async Task ScanDuringPlaybackAsync(MainWindow window, SettingsPage settings)
    {
        var output = App.Playback.ScanOutput ?? throw new InvalidOperationException("No PCM output");
        var firstSource = output.Source;
        var duration = output.TotalTime;
        TimeSpan Position() => GaplessScan ? output.QueuePosition(firstSource, duration) : App.Playback.Position;
        var idle = Stopwatch.StartNew();
        int baselineStart = output.ReadCount;
        await Task.Delay(1000);
        int baselineEnd = output.ReadCount;
        idle.Stop();

        if (GaplessScan)
        {
            var triggerAt = duration - TimeSpan.FromMilliseconds(250);
            await WaitAsync(() => Position() >= triggerAt, "Did not reach end of first track");
            Check(output.Source == firstSource, "First track ended before scan");
        }

        var scan = await MeasureScanAsync(output, async () =>
        {
            var button = (Button)settings.FindName("ScanButton");
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            await WaitAsync(() => LibraryScanState.IsRunning, "Scan did not start");
            VerifyControls(settings, true);
            settings = await ObserveAsync(window, settings, Position);
        });
        VerifyAudio("Settings idle", idle.Elapsed, output.MeasureReads(baselineStart, baselineEnd));
        var during = output.MeasureReads(scan.Start, scan.End);
        VerifyAudio("Scanning", scan.Elapsed, during);
        if (GaplessScan)
            Check(during.Transitions == 1, $"Expected one gapless transition during scan, got {during.Transitions}");
        if (RepeatScans)
            await ObserveWatcherAsync(output, settings);
    }

    private static async Task<(int Start, int End, TimeSpan Elapsed)> MeasureScanAsync(
        PcmOutputProvider output, Func<Task> trigger)
    {
        // Gunakan perubahan IsRunning agar batas scan tidak bergantung pada interval sampling UI.
        int start = -1, end = -1;
        var scan = new Stopwatch();
        void OnScanChanged(object? sender, EventArgs args)
        {
            if (LibraryScanState.IsRunning && start < 0)
            {
                scan.Start();
                start = output.ReadCount;
            }
            else if (!LibraryScanState.IsRunning && start >= 0 && end < 0)
            {
                end = output.ReadCount;
                scan.Stop();
            }
        }

        LibraryScanState.Changed += OnScanChanged;
        try
        {
            await trigger();
            await WaitAsync(() => end >= 0, "No completed scan after trigger");
        }
        finally
        {
            LibraryScanState.Changed -= OnScanChanged;
        }

        Check(App.Playback.ScanOutput == output, "PCM output changed during the test");
        await WaitAsync(() => output.ReadCount > end, "No PCM read after scan");
        return (start, end, scan.Elapsed);
    }

    private enum Change { Add, Update, Remove }

    private static async Task ObserveWatcherAsync(PcmOutputProvider output, SettingsPage settings)
    {
        // Setelah scan manual pertama, LibraryWatcher sudah mengawasi folder ini. Biarkan
        // pemberitahuan file dan timer aplikasi memulai setiap scan berikutnya.
        var paths = new string[128];
        for (int i = 0; i < paths.Length; i++)
            paths[i] = Path.Combine(Folder.FullName, "Library", $"watch-{i:D3}.wav");

        var status = (TextBlock)settings.FindName("StatusText");
        var watch = Stopwatch.StartNew();
        var previousTime = TimeSpan.Zero;
        var previousPosition = App.Playback.Position;
        int first = output.ReadCount, previous = first;
        for (int cycle = 1; cycle <= 10; cycle++)
        {
            foreach (var change in Enum.GetValues<Change>())
            {
                var scan = await MeasureScanAsync(output, () => Task.Run(() => ChangeFiles(paths, change)));
                var now = watch.Elapsed;
                int end = output.ReadCount;
                var position = App.Playback.Position;
                Check(App.Playback.IsPlaying && position > previousPosition, "Playback stalled during automatic scan");
                VerifyControls(settings, false);
                Check(status.Text == LibraryScanState.Status && status.Text.StartsWith("Done in ", StringComparison.Ordinal)
                    && !status.Text.Contains("unreadable"), $"Unexpected watcher status: {status.Text}");
                VerifyFiles(paths, change);
                Write($"Cycle {cycle}, {change}: {status.Text}");
                VerifyAudio("Automatic scan", scan.Elapsed, output.MeasureReads(scan.Start, scan.End));

                // Rentang berurutan juga memeriksa pembacaan di sela scan, termasuk waktu tunggu watcher.
                await WaitAsync(() => output.ReadCount > end, "No PCM read between scans");
                VerifyAudio("Including wait", now - previousTime, output.MeasureReads(previous, end));
                previousTime = now;
                previousPosition = position;
                previous = end;
            }
        }
        Write($"Watcher: 30 scans, {previous - first} continuous reads in {previousTime.TotalSeconds:F2} s");
    }

    private static void ChangeFiles(string[] paths, Change change)
    {
        foreach (string path in paths)
        {
            if (change == Change.Remove)
                File.Delete(path);
            else
                WriteSilence(path, 8000, change == Change.Add ? 800 : 1600);
        }
    }

    private static void VerifyFiles(string[] paths, Change change)
    {
        var tracks = App.Database.GetTracksByPath(paths);
        int expected = change == Change.Remove ? 0 : paths.Length;
        Check(tracks.Count == expected && App.Database.CountTracks() == Files + expected,
            $"Wrong track count after {change}");
        foreach (var (path, track) in tracks)
            Check(track.FileSize == new FileInfo(path).Length, $"Stale file size after {change}");
    }

    private static void VerifyAudio(string label, TimeSpan elapsed, PcmOutputProvider.ReadSummary summary)
    {
        Write($"{label}: {summary.Reads} PCM reads, {summary.DecodedBytes}/{summary.RequestedBytes} bytes from decoder, " +
            $"{summary.Incomplete} incomplete, {summary.DecodedDuration.TotalMilliseconds:F1} ms PCM in {elapsed.TotalMilliseconds:F1} ms, " +
            $"longest interval {summary.LongestInterval.TotalMilliseconds:F2} ms followed by {summary.DataAfterInterval.TotalMilliseconds:F1} ms PCM" +
            (GaplessScan ? $", gapless transitions: {summary.Transitions}" : ""));
        Check(summary.DecodedBytes > 0 && summary.Incomplete == 0, $"{label}: missing PCM data");
    }

    private static async Task<SettingsPage> ObserveAsync(MainWindow window, SettingsPage first, Func<TimeSpan> readPosition)
    {
        var playback = App.Playback;
        var initial = readPosition();
        var previous = initial;
        var watch = Stopwatch.StartNew();
        var recent = window.OpenScanPage("recent");
        await WaitAsync(() => recent.IsLoaded, "Recently Added did not load");
        var settings = (SettingsPage)window.OpenScanPage("settings");
        await WaitAsync(() => settings.IsLoaded, "Settings did not reload");
        Check(settings != first && LibraryScanState.IsRunning, "Did not return during scan");
        VerifyControls(settings, true);
        var status = (TextBlock)settings.FindName("StatusText");
        var navigation = watch.Elapsed;
        var onReturn = status.Text;

        // Waktu navigasi dipisahkan dari selang antarpanggilan Rendering di halaman yang sudah siap.
        int renders = 0;
        TimeSpan? lastRender = null;
        double maxGap = 0;
        void Rendering(object? sender, object args)
        {
            var now = watch.Elapsed;
            if (lastRender is { } last)
                maxGap = Math.Max(maxGap, (now - last).TotalMilliseconds);
            lastRender = now;
            renders++;
        }

        CompositionTarget.Rendering += Rendering;
        try
        {
            while (LibraryScanState.IsRunning)
            {
                Check(status.Text == LibraryScanState.Status, "Stale progress");
                Check(watch.Elapsed < TimeSpan.FromSeconds(40), "Scan timeout");
                await Task.Delay(16);
                var position = readPosition();
                Check(playback.IsPlaying && position >= previous, "Playback interrupted");
                previous = position;
            }
        }
        finally
        {
            CompositionTarget.Rendering -= Rendering;
        }

        watch.Stop();
        Write($"Returned during scan at {navigation.TotalMilliseconds:F0} ms, {onReturn}");
        Write($"Observed {watch.ElapsedMilliseconds} ms, playback advanced {(previous - initial).TotalMilliseconds:F0} ms");
        Write($"Rendering events after return: {renders}, largest interval: " +
            (renders >= 2 ? $"{maxGap:F1} ms" : "unavailable"));
        Check(previous > initial, "Playback did not advance");
        VerifyControls(settings, false);
        Write(status.Text);
        Check(status.Text == LibraryScanState.Status && status.Text.StartsWith("Done in ", StringComparison.Ordinal)
            && !status.Text.Contains("unreadable"), "Unexpected final status");
        return settings;
    }

    private static void VerifyControls(Page page, bool running)
    {
        foreach (string name in new[] { "ScanButton", "AddFolderButton", "FolderList" })
            Check(((Control)page.FindName(name)).IsEnabled == !running, $"{name} during scan={running}");
        var bar = (ProgressBar)page.FindName("ScanProgressBar");
        Check(bar.Visibility == (running ? Visibility.Visible : Visibility.Collapsed), $"Progress bar during scan={running}");
    }

    private static async Task WaitAsync(Func<bool> ready, string error)
    {
        var watch = Stopwatch.StartNew();
        while (!ready())
        {
            Check(watch.Elapsed < TimeSpan.FromSeconds(8), error);
            await Task.Delay(16);
        }
    }

    private static Track[] Prepare()
    {
        // Lagu di luar folder scan. LRC lokal menghindari pencarian lirik online.
        Track[] tracks = GaplessScan
            ? [PrepareTrack("first.wav", 4), PrepareTrack("second.wav", 60)]
            : [PrepareTrack("silence.wav", RepeatScans ? 180 : 60)];
        string music = Folder.CreateSubdirectory("Library").FullName;
        for (int i = 0; i < Files; i++)
            WriteSilence(Path.Combine(music, $"{i:D5}.wav"), 8000, 800);
        App.Database.AddFolder(music);
        return tracks;
    }

    private static Track PrepareTrack(string name, int seconds)
    {
        string file = Path.Combine(Folder.FullName, name);
        WriteSilence(file, 48000, seconds * 48000);
        File.WriteAllText(Path.ChangeExtension(file, ".lrc"), "[00:00.00]Playback test\n[00:30.00]Playback test");
        var track = TagReader.Read(file, FileStamp.From(new FileInfo(file)), out string? error);
        if (error is not null)
            throw new InvalidDataException(error);
        return track;
    }

    private static void WriteSilence(string path, int rate, int samples)
    {
        var format = new WaveFormat(rate, 16, 1);
        using var writer = new WaveFileWriter(path, format);
        var silence = new byte[samples * format.BlockAlign];
        writer.Write(silence, 0, silence.Length);
    }

    private static void Check(bool ok, string message)
    {
        if (!ok)
            throw new InvalidOperationException(message);
    }

    private static void Write(string message) => File.AppendAllText(Log, message + Environment.NewLine);

    internal static void Cleanup()
    {
        SqliteConnection.ClearAllPools();
        Folder.Delete(recursive: true);
    }
}
