using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Library;
using MusicPlayer.Services;

namespace MusicPlayer.Helpers;

internal static class QueuePlaylistDialog
{
    // Gunakan jendela asal, termasuk MiniPlayer dan layar penuh. Hanya pemilih file yang diganti di profil uji.
    internal static async Task<bool> SaveAsync(FrameworkElement source,
        Func<string, IReadOnlyList<Track>, XamlRoot?, Task<bool>> export)
    {
        if (source.XamlRoot is not { } root || Dialogs.IsOpen(root) || App.Playback.UpNext.Count == 0)
            return false;

        bool Available() => source.IsLoaded && source.XamlRoot == root && !Dialogs.IsOpen(root);
        try
        {
            var preview = await App.Playlists.PreviewQueueAsync(App.Playback.UpNext);
            if (!Available())
                return false;

            var name = new TextBox { Header = "Playlist name", Text = "Playing Next", MaxLength = 200 };
            var includeAuto = new CheckBox
            {
                Content = $"Include Autoplay ({preview.AutoplayCount})",
                Visibility = Formatters.VisibleIf(preview.AutoplayCount > 0),
                IsChecked = preview.Manual.Tracks.Count == 0
            };
            var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var libraryOnly = new CheckBox();
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = "Save Queue as Playlist",
                Content = new StackPanel { Spacing = 8, Children = { name, includeAuto, summary, libraryOnly } },
                PrimaryButtonText = "Save",
                SecondaryButtonText = "Export M3U",
                CloseButtonText = "Cancel"
            };

            QueuePlaylistSelection Selected() => includeAuto.IsChecked == true ? preview.All : preview.Manual;
            void UpdateButtons()
            {
                var selection = Selected();
                bool named = !string.IsNullOrWhiteSpace(name.Text);
                dialog.IsPrimaryButtonEnabled = named && selection.CanSave(libraryOnly.IsChecked == true);
                dialog.IsSecondaryButtonEnabled = named && selection.Tracks.Count > 0;
            }

            void UpdateSelection()
            {
                var selection = Selected();
                int count = selection.Tracks.Count;
                int available = selection.LibraryPaths.Count;
                bool mixed = available > 0 && selection.OutsideCount > 0;
                // Persetujuan melewati file luar tidak berlaku lagi ketika jumlah pilihan berubah.
                libraryOnly.IsChecked = false;
                libraryOnly.Visibility = Formatters.VisibleIf(mixed);
                libraryOnly.Content = $"Save library songs only ({available})";
                summary.Text = count == 0 ? "Select Autoplay to include upcoming songs."
                    : selection.OutsideCount == 0 ? $"{Formatters.Count(count, "song")} from Playing Next, in the order shown when you opened this dialog."
                    : available == 0 ? $"{Formatters.Count(count, "song")} outside your library. Use Export M3U to keep the full selection."
                    : $"{available} of {count} songs can be saved. Export M3U also includes {Formatters.Count(selection.OutsideCount, "song")} outside your library.";
                dialog.DefaultButton = selection.OutsideCount == 0 ? ContentDialogButton.Primary : ContentDialogButton.None;
                UpdateButtons();
            }

            name.TextChanging += (_, _) => UpdateButtons();
            name.Loaded += (_, _) =>
            {
                name.Focus(FocusState.Programmatic);
                name.SelectAll();
            };
            includeAuto.Checked += (_, _) => UpdateSelection();
            includeAuto.Unchecked += (_, _) => UpdateSelection();
            libraryOnly.Checked += (_, _) => UpdateButtons();
            libraryOnly.Unchecked += (_, _) => UpdateButtons();
            UpdateSelection();

            var result = await dialog.ShowAsync();
            var selection = Selected();
            string title = name.Text.Trim();
            if (result == ContentDialogResult.None || title.Length == 0 || selection.Tracks.Count == 0)
                return false;
            if (result == ContentDialogResult.Secondary)
                return await export(title, selection.Tracks, root);

            if (await App.Playlists.SaveQueueAsync(title, selection, libraryOnly.IsChecked == true) is not null)
                return true;
            if (Available())
                await Dialogs.ShowMessageAsync("Queue Not Saved",
                    "The library changed. Review Playing Next and try again.", root);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or COMException)
        {
            if (Available())
                await Dialogs.ShowMessageAsync("Couldn't Save Queue", ex.Message, root);
        }
        return false;
    }
}
