using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using Windows.Foundation;

namespace MusicPlayer;

internal static partial class ScanPlaybackProfile
{
    private const string KeepQueue = "Play One (Keep Queue)";
    private const string ReplaceQueue = "Play from Here (Replace Queue)";

    // Jalankan menu asli dengan WAV hening di folder profil, tanpa membuka koleksi pengguna.
    private static async Task VerifyQueueActionsAsync(MainWindow window)
    {
        var player = App.Playback;
        Check(!player.UseExclusiveMode && player.CurrentTrack is null, "Expected a new shared-mode session");
        await WaitAsync(() => window.Content.XamlRoot is not null && window.Content.ActualSize.X > 0,
            "The window is not ready for a context menu");
        var db = App.Database;
        db.AddFolder(Folder.CreateSubdirectory("Catalog").FullName);
        var songs = new[] { "first.wav", "second.wav", "third.wav" }
            .Select(name => PrepareTrack(Path.Combine("Catalog", name), 30)).ToArray();
        db.UpsertTracks(songs);
        var paths = songs.Select(t => t.FilePath).ToArray();
        var tracks = AudioFiles.ToTracks(db, paths);
        var (a, b, c) = (tracks[0], tracks[1], tracks[2]);
        var outside = PrepareTrack("outside.wav", 30).FilePath;
        var external = AudioFiles.ToTracks(db, new[] { outside }).Single();
        var empty = new MenuFlyout();
        TrackMenu.AddQueueItems(empty, Array.Empty<Track>());
        Check(empty.Items.Count == 2 && empty.Items.All(i => !i.IsEnabled), "Empty selection enabled");
        var batch = new MenuFlyout();
        TrackMenu.AddQueueItems(batch, tracks);
        await InvokeQueueItemAsync(window, batch, "Play Next");
        await WaitAsync(() => player.CurrentTrack is not null, "Play Next did not start the selection");
        Write($"Idle Play Next: {Path.GetFileName(player.CurrentTrack!.FilePath)}, then "
            + string.Join(", ", player.UpNext.Select(e => Path.GetFileName(e.Track.FilePath))));
        Check(player.CurrentTrack == a && player.UpNext.Select(e => e.Track).SequenceEqual(new[] { b, c }),
            "Idle Play Next changed the selected order");
        await WaitAsync(() => player.IsPlaying && player.Position.TotalSeconds > 0.25, "Silent WAV did not start");
        player.TogglePlayPause();
        var position = player.Position;
        await InvokeQueueItemAsync(window, TrackMenu.CreateForTrack(tracks, 1), "Play Next");
        await InvokeQueueItemAsync(window, TrackMenu.CreateForTrack(new[] { external }, 0), "Add to Queue");
        Check(!player.IsPlaying && player.Position == position && player.CurrentTrack == a &&
            player.UpNext.Select(e => e.Track).SequenceEqual(new[] { b, b, c, external }),
            "Play Next or Add to Queue changed the current song, position or order");
        Write("Queue: paused position, duplicates and external add preserved");

        player.IsShuffle = true;
        var shuffled = player.UpNext.ToArray();
        await InvokeQueueItemAsync(window, TrackMenu.CreateForTrack(tracks, 2), KeepQueue);
        var kept = player.CaptureSession()!;
        Check(player.CurrentTrack == c && player.UpNext.SequenceEqual(shuffled) && player.IsShuffle &&
            kept.Previous.SequenceEqual(new[] { a.FilePath }) && kept.ExternalPaths.SequenceEqual(new[] { outside }),
            "Play One changed the shuffled queue or lost the external track");
        player.IsShuffle = false;
        var history = TrackMenu.CreateForHistory(c);
        Check(!history.Items.OfType<MenuFlyoutItem>().Any(i => i.Text == ReplaceQueue), "History can replace the queue");
        await InvokeQueueItemAsync(window, history, KeepQueue);
        Check(player.CaptureSession()!.Previous.SequenceEqual(kept.Previous) &&
            player.UpNext.Select(e => e.Track).SequenceEqual(new[] { b, b, c, external }),
            "Replaying the current song duplicated Previous or lost the unshuffled queue");
        Write("Queue: Play One and History kept the shuffled and original order");

        var secondCopy = player.UpNext[1];
        await InvokeQueueItemAsync(window, TrackMenu.CreateForQueueEntry(secondCopy), "Skip to This Song");
        Check(player.CurrentTrack == b && player.UpNext.Select(e => e.Track).SequenceEqual(new[] { c, external }),
            "Skip did not use the selected occurrence");
        player.PlayFromQueue(secondCopy);
        Check(player.UpNext.Count == 2 && player.CurrentTrack == b, "Stale entry changed the queue");

        var list = new[] { a, b, a, c, b, b };
        await InvokeQueueItemAsync(window, TrackMenu.CreateForTrack(list, 2), ReplaceQueue);
        var replaced = player.CaptureSession()!;
        Check(player.CurrentTrack == a && replaced.Previous.SequenceEqual(new[] { a.FilePath, b.FilePath }) &&
            player.UpNext.Select(e => e.Track).SequenceEqual(new[] { c, b, b }) && replaced.ExternalPaths.Count == 0,
            "Play from Here lost the selected index or retained the old queue");
        var lastCopy = player.UpNext[2];
        await InvokeQueueItemAsync(window, TrackMenu.CreateForQueueEntry(player.UpNext[1]), "Remove from Queue");
        Check(player.UpNext.Count == 2 && ReferenceEquals(player.UpNext[1], lastCopy), "Removed the wrong duplicate");
        Write("Queue: skip, replacement and removal used the exact occurrence");

        player.AutoplaySource = (_, excluded, _) => excluded.Contains(c.FilePath) ? Array.Empty<Track>() : new[] { c };
        player.AutoplayEnabled = true;
        player.ClearQueue();
        var automatic = player.UpNext.Single();
        Check(automatic.IsAutoplay && automatic.Subtitle.StartsWith("Autoplay · ", StringComparison.Ordinal),
            "Autoplay row was not identified");
        await InvokeQueueItemAsync(window, TrackMenu.CreateForTrack(tracks, 1), "Add to Queue");
        Check(player.UpNext.Count == 2 && player.UpNext[0].Track == b && !player.UpNext[0].IsAutoplay
            && ReferenceEquals(player.UpNext[1], automatic), "Add to Queue went below Autoplay");
        // Biarkan lagu pendek selesai sendiri, termasuk bila engine sudah menyiapkan sambungan gapless.
        var single = PrepareTrack("once.wav", 3);
        await InvokeQueueItemAsync(window, TrackMenu.CreateForTrack(new[] { single, a }, 0), KeepQueue);
        Check(player.CurrentTrack == single && player.UpNext[0].Track == b, "Play One replaced the manual choice");
        await WaitAsync(() => player.CurrentTrack == b && player.IsPlaying, "Play One did not return to the queue");
        Check(player.UpNext.Single() == automatic, "Autoplay replaced a manual selection");
        Write("Queue: Play One finished naturally, followed by the manual selection before Autoplay");
    }

    private static async Task InvokeQueueItemAsync(MainWindow window, MenuFlyout menu, string label)
    {
        var item = menu.Items.OfType<MenuFlyoutItem>().Single(i => i.Text == label);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        menu.Closed += (_, _) => closed.TrySetResult();
        menu.ShowAt(window.Content, new Point(250, 150));
        await WaitAsync(() => item.IsLoaded && item.ActualWidth > 0, "Menu did not open for " + label);
        Check(item.IsEnabled && !string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(item)),
            "Missing action or accessible description for " + label);
        Check(FindLabel(item, label) is { IsTextTrimmed: false }, "Menu label missing or trimmed: " + label);
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(8));
    }

    private static TextBlock? FindLabel(DependencyObject parent, string text)
    {
        if (parent is TextBlock label && label.Text == text)
            return label;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            if (FindLabel(VisualTreeHelper.GetChild(parent, i), text) is { } child)
                return child;
        }
        return null;
    }
}
