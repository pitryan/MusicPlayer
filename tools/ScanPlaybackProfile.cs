using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Audio;
using MusicPlayer.Library;
using MusicPlayer.Pages;
using MusicPlayer.Services;
using NAudio.Wave;

namespace MusicPlayer;

// Hanya dikompilasi di konfigurasi ScanPlayback. Pakai navigasi dan kontrol yang sama dengan aplikasi.
public sealed partial class MainWindow
{
    internal Page OpenScanPage(string tag)
    {
        ShowSection(tag);
        return (Page)ContentFrame.Content;
    }
}

internal static class ScanPlaybackProfile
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
            File.WriteAllText(Log, $"Process {Environment.ProcessId}, {Files} files{Environment.NewLine}");
            window.Title = "AppMus · Scan playback test";
            Check(!GaplessScan || !RepeatScans, "Use --gapless-scan and --repeat-scans separately");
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
