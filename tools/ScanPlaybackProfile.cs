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
    internal static readonly DirectoryInfo Folder = Directory.CreateTempSubdirectory("AppMus-ScanPlayback-");
    private static readonly string Log = Path.Combine(AppContext.BaseDirectory, "scan-playback.log");

    internal static async Task RunAsync(MainWindow window)
    {
        try
        {
            File.WriteAllText(Log, $"Process {Environment.ProcessId}, {Files} files{Environment.NewLine}");
            window.Title = "AppMus · Scan playback test";
            var track = await Task.Run(Prepare);
            Check(!App.Playback.UseExclusiveMode, "Shared mode required");
            App.Playback.PlayQueue(new[] { track }, 0);
            await WaitAsync(() => App.Playback.IsPlaying && App.Playback.Position.TotalSeconds >= 0.5,
                "Playback did not start");

            var settings = (SettingsPage)window.OpenScanPage("settings");
            await WaitAsync(() => settings.IsLoaded, "Settings did not load");
            VerifyControls(settings, false);
            await ScanDuringPlaybackAsync(window, settings);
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
        var idle = Stopwatch.StartNew();
        int baselineStart = output.ReadCount;
        await Task.Delay(1000);
        int baselineEnd = output.ReadCount;
        idle.Stop();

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
            else if (!LibraryScanState.IsRunning)
            {
                end = output.ReadCount;
                scan.Stop();
            }
        }

        LibraryScanState.Changed += OnScanChanged;
        try
        {
            var button = (Button)settings.FindName("ScanButton");
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            await WaitAsync(() => LibraryScanState.IsRunning, "Scan did not start");
            VerifyControls(settings, true);
            await ObserveAsync(window, settings);
        }
        finally
        {
            LibraryScanState.Changed -= OnScanChanged;
        }

        Check(App.Playback.ScanOutput == output, "PCM output changed during the test");
        await WaitAsync(() => output.ReadCount > end, "No PCM read after scan");
        VerifyAudio("Settings idle", idle.Elapsed, output.MeasureReads(baselineStart, baselineEnd));
        VerifyAudio("Scanning", scan.Elapsed, output.MeasureReads(start, end));
    }

    private static void VerifyAudio(string label, TimeSpan elapsed, PcmOutputProvider.ReadSummary summary)
    {
        Write($"{label}: {summary.Reads} PCM reads, {summary.DecodedBytes}/{summary.RequestedBytes} bytes from decoder, " +
            $"{summary.Incomplete} incomplete, {summary.DecodedDuration.TotalMilliseconds:F1} ms PCM in {elapsed.TotalMilliseconds:F1} ms, " +
            $"longest interval {summary.LongestInterval.TotalMilliseconds:F2} ms followed by {summary.DataAfterInterval.TotalMilliseconds:F1} ms PCM");
        Check(summary.DecodedBytes > 0 && summary.Incomplete == 0, $"{label}: missing PCM data");
    }

    private static async Task ObserveAsync(MainWindow window, SettingsPage first)
    {
        var playback = App.Playback;
        var initial = playback.Position;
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
                var position = playback.Position;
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

    private static Track Prepare()
    {
        // Lagu panjang di luar folder scan. LRC lokal menghindari pencarian lirik online.
        string file = Path.Combine(Folder.FullName, "silence.wav");
        WriteSilence(file, 48000, 60 * 48000);
        File.WriteAllText(Path.ChangeExtension(file, ".lrc"), "[00:00.00]Playback test\n[00:30.00]Playback test");
        var track = TagReader.Read(file, FileStamp.From(new FileInfo(file)), out string? error);
        if (error is not null)
            throw new InvalidDataException(error);
        string music = Folder.CreateSubdirectory("Library").FullName;
        for (int i = 0; i < Files; i++)
            WriteSilence(Path.Combine(music, $"{i:D5}.wav"), 8000, 800);
        App.Database.AddFolder(music);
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
