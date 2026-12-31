using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Controls;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using Windows.System;

namespace MusicPlayer;

public sealed partial class MainWindow
{
    internal Button UndoActionForProfile => QueueUndoAction;
    internal bool UndoNoticeVisible => QueueUndoNotice.Visibility == Visibility.Visible;
    internal void ShowQueueForProfile() => ShowRightPanel(queue: true, lyrics: false);
    internal QueueView? QueueForProfile => QueuePanel.Child as QueueView;
}

internal static partial class ScanPlaybackProfile
{
    private static async Task VerifyQueueUndoAsync(MainWindow window)
    {
        var player = App.Playback;
        Check(!player.UseExclusiveMode && player.CurrentTrack is null && !player.CanUndoQueue,
            "Expected an empty, shared-mode profile");
        await WaitAsync(() => window.Content.XamlRoot is not null && window.Content.ActualSize.X > 0,
            "The window is not ready");
        Check(ShortcutKeys.Resolve(VirtualKey.Z, true, false) == ShortcutAction.UndoQueue &&
              ShortcutKeys.Resolve(VirtualKey.Z, true, true) == ShortcutAction.None &&
              ShortcutKeys.Resolve(VirtualKey.Z, false, false) == ShortcutAction.None, "Wrong Ctrl+Z scope");

        var db = App.Database;
        db.AddFolder(Folder.CreateSubdirectory("Catalog").FullName);
        var songs = new[] { "one.wav", "two.wav", "three.wav" }
            .Select(name => PrepareTrack(Path.Combine("Catalog", name), 30)).ToArray();
        db.UpsertTracks(songs);
        var tracks = AudioFiles.ToTracks(db, songs.Select(t => t.FilePath).ToArray());
        var (a, b, c) = (tracks[0], tracks[1], tracks[2]);
        var external = AudioFiles.ToTracks(db, new[] { PrepareTrack("outside.wav", 30).FilePath }).Single();
        player.PlayQueue(new[] { a, b, b, c, external }, 0);
        await WaitAsync(() => player.IsPlaying, "Initial track did not start");
        var original = player.CaptureSession()!;
        Check(!player.IsShuffle && !player.CanUndoQueue, "Unexpected initial undo or shuffle");

        player.PlayShuffled(new[] { b, c });
        await WaitAsync(() => player.IsPlaying && player.Position.TotalSeconds > 0.25 &&
            window.UndoNoticeVisible && window.UndoActionForProfile.ActualWidth > 0, "Missing Undo notice");
        player.TogglePlayPause();
        var paused = player.CaptureSession()!;
        Check(player.IsShuffle && paused.UpNext.Count == 1 &&
            AutomationProperties.GetName(window.UndoActionForProfile) == "Restore previous queue (Ctrl+Z)",
            "Missing Shuffle or wrong action label");
        await InvokeUndoAsync(window.UndoActionForProfile);
        var restored = player.CaptureSession()!;
        Check(!window.UndoNoticeVisible && !player.IsPlaying && !player.IsShuffle &&
            restored.Current == paused.Current && restored.Position == paused.Position &&
            restored.Previous.SequenceEqual(paused.Previous) && restored.UpNext.SequenceEqual(original.UpNext) &&
            restored.ExternalPaths.SequenceEqual(new[] { external.FilePath }), "Replacement Undo changed playback");
        Write("Undo notice restored the previous queue, duplicates, external path and shuffle without restarting");

        // Setelah pemberitahuan hilang, tombol di panel yang baru dibuat harus tetap bisa dipakai.
        var firstCopy = player.UpNext[0];
        await InvokeQueueItemAsync(window, TrackMenu.CreateForQueueEntry(player.UpNext[1]), "Remove from Queue");
        Check(window.UndoNoticeVisible && player.UpNext.Count == 3, "Remove notice missing");
        await WaitAsync(() => !window.UndoNoticeVisible, "Undo notice did not expire");
        window.ShowQueueForProfile();
        await WaitAsync(() => window.QueueForProfile is { IsLoaded: true }, "Queue panel not loaded");
        var panel = window.QueueForProfile!;
        var modes = (QueueModeButtons)panel.FindName("QueueModes");
        var undo = (Button)modes.FindName("UndoButton");
        var clear = (Button)panel.FindName("ClearQueueButton");
        await WaitAsync(() => undo.ActualWidth > 0 && undo.IsEnabled, "No Undo after notice timeout");
        Check(AutomationProperties.GetName(undo) == "Undo song removal (Ctrl+Z)" &&
            !((TextBlock)panel.FindName("QueueCountText")).IsTextTrimmed, "Wrong button label or clipped count");
        await InvokeUndoAsync(undo);
        Check(ReferenceEquals(firstCopy, player.UpNext[0]) && player.CaptureSession()!.UpNext.SequenceEqual(original.UpNext),
            "Restored the wrong occurrence");
        Write("Undo after notice timeout restored the right duplicate from a freshly opened panel");

        player.IsShuffle = true;
        var shuffled = player.CaptureSession()!;
        ((IInvokeProvider)new ButtonAutomationPeer(clear)).Invoke();
        await WaitAsync(() => player.UpNext.Count == 0 && undo.Visibility == Visibility.Visible &&
            !clear.IsEnabled && undo.IsEnabled, "Clear did not leave an accessible Undo");
        Check(!window.UndoNoticeVisible && AutomationProperties.GetName(undo) == "Undo clear queue (Ctrl+Z)",
            "Duplicate or wrong clear action");
        await InvokeUndoAsync(undo);
        App.Session.SaveNow();
        var disk = PlaybackSessionFile.Load(Path.Combine(Folder.FullName, "session.json"))!;
        Check(disk.UpNext.SequenceEqual(shuffled.UpNext) && disk.Previous.SequenceEqual(paused.Previous) &&
            disk.ExternalPaths.SequenceEqual(original.ExternalPaths) && player.IsShuffle && !player.IsPlaying &&
            player.Position == paused.Position && db.GetRecentPlays().Count == 0, "Undo changed the session or history");
        player.IsShuffle = false;
        Check(player.CaptureSession()!.UpNext.SequenceEqual(original.UpNext), "Lost original order on unshuffle");
        Write("Clear and Undo preserved shuffled session, original order, paused position and history");

        // Perubahan baris pertama juga harus membatalkan persiapan gapless yang sudah tidak cocok.
        var shortTrack = PrepareTrack("short.wav", 4);
        player.PlayQueue(new[] { shortTrack, b, c }, 0);
        await WaitAsync(() => player.IsPlaying && player.Position.TotalSeconds > 0.3, "No silent playback");
        player.RemoveFromQueue(player.UpNext[0]);
        await WaitAsync(() => player.Position.TotalSeconds > 0.8 && undo.IsEnabled, "Removal interrupted playback");
        var position = player.Position;
        await InvokeUndoAsync(undo);
        Check(player.CurrentTrack == shortTrack && player.IsPlaying && player.Position >= position,
            "Undo restarted the active song");
        await WaitAsync(() => player.CurrentTrack == b && player.IsPlaying, "Restored track was not next");
        Check(player.UpNext.Single().Track == c && !player.CanUndoQueue, "Stale state after transition");
        Write("Shared playback continued into the restored first song");
    }

    private static async Task InvokeUndoAsync(Button action)
    {
        Check(action.IsEnabled && action.Visibility == Visibility.Visible && App.Playback.CanUndoQueue,
            "Undo unavailable");
        ((IInvokeProvider)new ButtonAutomationPeer(action)).Invoke();
        await WaitAsync(() => !App.Playback.CanUndoQueue, "Undo was not consumed");
    }
}
