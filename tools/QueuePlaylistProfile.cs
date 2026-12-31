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
using MusicPlayer.Controls;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using Windows.Graphics;

namespace MusicPlayer;

internal static partial class ScanPlaybackProfile
{
    private static async Task VerifyQueuePlaylistAsync(MainWindow window)
    {
        var player = App.Playback;
        var db = App.Database;
        Check(!player.UseExclusiveMode && player.CurrentTrack is null, "Expected an empty, shared-mode profile");
        window.ShowQueueForProfile();
        await WaitAsync(() => window.QueueForProfile is { IsLoaded: true }, "Playing Next did not open");
        var panel = window.QueueForProfile!;
        var modes = (QueueModeButtons)panel.FindName("QueueModes");
        var save = (Button)modes.FindName("SaveQueueButton");
        Check(!save.IsEnabled, "Save enabled for empty queue");
        db.AddFolder(Folder.CreateSubdirectory("Catalog").FullName);
        var songs = new[] { "one.wav", "two.wav", "three.wav", "auto.wav" }
            .Select(name => PrepareTrack(Path.Combine("Catalog", name), 30)).ToArray();
        db.UpsertTracks(songs);
        var tracks = AudioFiles.ToTracks(db, songs.Select(t => t.FilePath).ToArray());
        var (a, b, c, auto) = (tracks[0], tracks[1], tracks[2], tracks[3]);
        var outside = AudioFiles.ToTracks(db, new[] { PrepareTrack("outside.wav", 30).FilePath }).Single();

        async Task<ContentDialog> WaitForDialogAsync(XamlRoot? owner = null)
        {
            ContentDialog? Dialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(owner ?? modes.XamlRoot)
                .Select(p => p.Child).OfType<ContentDialog>().FirstOrDefault();
            await WaitAsync(() => Dialog() is { IsLoaded: true, ActualWidth: > 0 }, "No queue dialog");
            return Dialog()!;
        }
        static void Invoke(Button button)
        {
            Check(button.IsEnabled && button.Visibility == Visibility.Visible, "Button unavailable");
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        }
        static Button? FindButton(DependencyObject node, string part)
        {
            if (node is Button match && match.Name == part)
                return match;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                if (FindButton(VisualTreeHelper.GetChild(node, i), part) is { } child)
                    return child;
            }
            return null;
        }
        static Button CheckedButton(ContentDialog dialog, string part)
        {
            // Tombol ada dalam namescope template WinUI, bukan di Content milik aplikasi.
            var button = FindButton(dialog, part) ?? throw new InvalidOperationException("Missing dialog button " + part);
            var label = new TextBlock
            {
                Text = (string)button.Content, FontSize = button.FontSize,
                FontFamily = button.FontFamily, FontWeight = button.FontWeight
            };
            label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            double space = button.ActualWidth - button.Padding.Left - button.Padding.Right;
            Check(space + 1 >= label.DesiredSize.Width,
                $"Clipped {part}: {label.DesiredSize.Width} DIP needed, {space} available");
            return button;
        }
        static void Choose(ContentDialog dialog, string part) => Invoke(CheckedButton(dialog, part));

        player.PlayQueue(new[] { a, b, c, b, c }, 0);
        await WaitAsync(() => player.IsPlaying && player.Position.TotalSeconds > 0.25, "No silent playback");
        player.TogglePlayPause();
        player.IsShuffle = true;
        player.UpNext.Move(0, 2);
        player.RemoveFromQueue(player.UpNext[1]);
        var before = player.CaptureSession()!;
        await WaitAsync(() => save.IsEnabled && save.ActualWidth > 0, "Save did not follow the queue");
        Check(!((TextBlock)panel.FindName("QueueCountText")).IsTextTrimmed, "Clipped queue count with Save and Undo");
        Invoke(save);
        var dialog = await WaitForDialogAsync();
        var content = (StackPanel)dialog.Content;
        var name = content.Children.OfType<TextBox>().Single();
        Check(content.Children.OfType<CheckBox>().All(box => box.Visibility == Visibility.Collapsed),
            "Irrelevant options visible");
        name.Text = "  ";
        await WaitAsync(() => !dialog.IsPrimaryButtonEnabled && !dialog.IsSecondaryButtonEnabled, "Blank name accepted");
        name.Text = "  夜のドライブ  ";
        await WaitAsync(() => dialog.IsPrimaryButtonEnabled && dialog.IsSecondaryButtonEnabled, "Valid name rejected");
        Choose(dialog, "PrimaryButton");
        await WaitAsync(() => AutomationProperties.GetName(save) == "Queue saved", "Save did not complete");
        var first = App.Playlists.GetHeaders().Single();
        var after = player.CaptureSession()!;
        Check(first.Name == "夜のドライブ" && !first.IsSmart &&
            App.Playlists.GetEntries(first.Id).Select(e => e.Track.FilePath).SequenceEqual(before.UpNext.Select(e => e.Path)),
            "Wrong playlist name, duplicate order or selection");
        Check(player.CanUndoQueue && player.IsShuffle && !player.IsPlaying && after.Position == before.Position &&
            after.Current == before.Current && after.Previous.SequenceEqual(before.Previous) &&
            after.UpNext.SequenceEqual(before.UpNext) && db.GetRecentPlays().Count == 0, "Save altered playback or Undo");
        player.UndoQueue();
        Check(player.UpNext.Count == 4, "Undo lost after save");
        Write("Save: trimmed Unicode name, shuffled duplicates, paused position, history and Undo preserved");

        player.IsShuffle = false;
        // Ukur juga dialog dalam ruang setara MiniPlayer tanpa mengambil alih layar penuh pengguna.
        double scale = modes.XamlRoot.RasterizationScale;
        window.AppWindow.ResizeClient(new SizeInt32((int)Math.Round(380 * scale), (int)Math.Round(512 * scale)));
        await WaitAsync(() => modes.XamlRoot.Size.Width <= 381, "Could not measure compact queue dialog");
        player.AutoplaySource = (_, _, _) => new[] { auto };
        player.AutoplayEnabled = true;
        player.PlayQueue(new[] { a }, 0);
        player.EnqueueSelection(new[] { b, outside, b, outside, c }, false);
        var mixed = player.CaptureSession()!;
        Check(mixed.UpNext.Count == 6 && mixed.UpNext[^1].IsAutoplay, "Wrong mixed fixture");
        static Task<bool> NoPicker(string _, System.Collections.Generic.IReadOnlyList<Track> __, XamlRoot? ___) =>
            throw new InvalidOperationException("Unexpected export");
        var pending = QueuePlaylistDialog.SaveAsync(modes, NoPicker);
        dialog = await WaitForDialogAsync();
        content = (StackPanel)dialog.Content;
        var options = content.Children.OfType<CheckBox>().ToArray();
        var summary = content.Children.OfType<TextBlock>().Single();
        Check(options[0].IsChecked == false && summary.Text.Contains("3 of 5") && !dialog.IsPrimaryButtonEnabled &&
            dialog.IsSecondaryButtonEnabled, "Wrong manual count or silent partial save");
        options[1].IsChecked = true;
        Check(dialog.IsPrimaryButtonEnabled, "Explicit library-only selection refused");
        options[0].IsChecked = true;
        Check(!dialog.IsPrimaryButtonEnabled && options[1].IsChecked == false && summary.Text.Contains("4 of 6"),
            "Autoplay did not update counts and reset consent");
        dialog.Hide();
        Check(!await pending && App.Playlists.GetHeaders().Count == 1, "Cancel created a playlist");
        Write("Mixed: counted external occurrences, Autoplay opt-in, partial consent reset and cancel passed");

        // Ganti hanya picker Windows dengan file di folder sementara. Dialog dan penulisan M3U tetap asli.
        string file = Path.Combine(Folder.FullName, "queue.m3u8");
        pending = QueuePlaylistDialog.SaveAsync(modes, (title, selection, root) =>
            PlaylistFiles.ExportToPathAsync(title, selection, file, root));
        dialog = await WaitForDialogAsync();
        content = (StackPanel)dialog.Content;
        content.Children.OfType<CheckBox>().First().IsChecked = true;
        content.Children.OfType<CheckBox>().Last().IsChecked = true;
        player.Next();
        Choose(dialog, "SecondaryButton");
        Check(await pending && File.Exists(file), "No M3U export");
        var paths = File.ReadAllLines(file).Where(line => line.Length > 0 && !line.StartsWith('#'));
        Check(paths.SequenceEqual(mixed.UpNext.Select(item => Path.GetRelativePath(Folder.FullName, item.Path).Replace('\\', '/'))) &&
            player.CurrentTrack == b && App.Playlists.GetHeaders().Count == 1, "Export lost rows or rewound playback");
        Write("M3U: full original selection retained across a track change, including duplicates and Autoplay");

        pending = QueuePlaylistDialog.SaveAsync(modes, NoPicker);
        dialog = await WaitForDialogAsync();
        ((StackPanel)dialog.Content).Children.OfType<CheckBox>().Last().IsChecked = true;
        Choose(dialog, "PrimaryButton");
        Check(await pending, "Library-only save failed");
        var second = App.Playlists.GetHeaders().Single(p => p.Id != first.Id);
        Check(App.Playlists.GetEntries(second.Id).Select(e => e.Track.FilePath).SequenceEqual(new[] { b.FilePath, c.FilePath }) &&
            db.GetFolders().Count == 1 && db.CountTracks() == 4, "Wrong subset or unexpected import");

        player.AutoplayEnabled = false;
        player.ClearQueue();
        Check(!save.IsEnabled, "Save still enabled for empty queue");
        player.AddToQueue(outside);
        pending = QueuePlaylistDialog.SaveAsync(modes, (_, _, _) => Task.FromResult(false));
        dialog = await WaitForDialogAsync();
        Check(!dialog.IsPrimaryButtonEnabled && dialog.IsSecondaryButtonEnabled, "External-only save options incorrect");
        Choose(dialog, "SecondaryButton");
        Check(!await pending && App.Playlists.GetHeaders().Count == 2 && db.CountTracks() == 4,
            "Picker cancellation changed the library");
        Write("Library-only saved the approved subset. External-only picker cancellation left library intact");

        player.ClearQueue();
        player.AutoplayEnabled = true;
        Check(player.UpNext.Single().IsAutoplay, "Missing automatic suggestion");
        pending = QueuePlaylistDialog.SaveAsync(modes, NoPicker);
        dialog = await WaitForDialogAsync();
        var include = ((StackPanel)dialog.Content).Children.OfType<CheckBox>().First();
        Check(include.IsChecked == true && dialog.IsPrimaryButtonEnabled, "Autoplay-only queue unavailable");
        include.IsChecked = false;
        Check(!dialog.IsPrimaryButtonEnabled && !dialog.IsSecondaryButtonEnabled, "Empty selection still enabled");
        dialog.Hide();
        Check(!await pending && App.Playlists.GetHeaders().Count == 2, "Autoplay cancel created a playlist");
        Write($"Compact dialog: {modes.XamlRoot.Size.Width} DIP, labels and Autoplay-only toggle passed");

        // Setiap jendela pemutar punya XamlRoot dan HWND sendiri. Hindari mengambil alih desktop saat pengujian.
        player.AutoplayEnabled = false;
        player.EnqueueSelection(new[] { a, b, b, c }, false);
        player.RemoveFromQueue(player.UpNext[^1]);
        Check(player.CanUndoQueue, "No Undo alongside Save");
        AppSettings.Set("MiniPlayerPanel", "queue");
        AppSettings.Set("FullScreenQueue", true);
        await CheckWindowAsync(new MiniPlayerWindow(), "MiniPlayer");
        await CheckWindowAsync(new NowPlayingWindow(window.AppWindow.Id), "Now Playing");

        async Task CheckWindowAsync(Window owner, string title)
        {
            try
            {
                var appWindow = owner.AppWindow;
                if (owner is NowPlayingWindow)
                    appWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped);
                appWindow.Move(new PointInt32(-30000, -30000));
                appWindow.Show(false);
                await WaitAsync(() => FindButton(owner.Content, "SaveQueueButton") is { IsLoaded: true, ActualWidth: > 0 },
                    title + " queue missing");
                var button = FindButton(owner.Content, "SaveQueueButton")!;
                var root = button.XamlRoot;
                Check(FindLabel(owner.Content, "Playing Next") is { IsTextTrimmed: false }, title + " title clipped");
                Check(Microsoft.UI.Win32Interop.GetWindowFromWindowId(root.ContentIslandEnvironment.AppWindowId)
                    == WinRT.Interop.WindowNative.GetWindowHandle(owner), title + " wrong picker owner");
                Invoke(button);
                var popup = await WaitForDialogAsync(root);
                Check(Dialogs.IsOpen(root) && !Dialogs.IsAnyOpen, title + " dialog attached to main window");
                CheckedButton(popup, "SecondaryButton");
                ((StackPanel)popup.Content).Children.OfType<TextBox>().Single().Text = title;
                Choose(popup, "PrimaryButton");
                await WaitAsync(() => AutomationProperties.GetName(button) == "Queue saved", title + " save failed");
                var id = App.Playlists.GetHeaders().Single(p => p.Name == title).Id;
                Check(App.Playlists.GetEntries(id).Select(e => e.Track.FilePath).SequenceEqual(new[] { a.FilePath, b.FilePath, b.FilePath })
                    && player.CanUndoQueue, title + " saved the wrong rows or lost Undo");
                Write($"{title}: {root.Size.Width} DIP, correct owner, labels, duplicates and Undo");
            }
            finally
            {
                owner.Close();
            }
        }
    }
}
