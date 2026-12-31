using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicPlayer.Helpers;

/// <summary>Dialog kecil yang dipakai bersama: nama playlist, konfirmasi hapus, dan lagu yang sudah ada di playlist.</summary>
public static class Dialogs
{
    /// <summary>
    /// Ada ContentDialog yang sedang terbuka (misalnya "Still saving"). WinUI hanya bisa menampilkan satu sekaligus; dialog
    /// kedua gagal dengan exception.
    /// </summary>
    public static bool IsAnyOpen => IsOpen(App.MainWindow.Content?.XamlRoot);

    internal static bool IsOpen(XamlRoot? root) => root is not null &&
        System.Linq.Enumerable.Any(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root), p => p.Child is ContentDialog);

    /// <summary>Menanyakan nama (playlist baru atau ganti nama). Null kalau dibatalkan.</summary>
    public static async Task<string?> AskNameAsync(string title, string primaryButton, string initialName = "")
    {
        var box = new TextBox { Text = initialName, PlaceholderText = "Playlist name", MaxLength = 200 };
        var dialog = Create(title, box, primaryButton);
        dialog.IsPrimaryButtonEnabled = initialName.Trim().Length > 0;

        // Tombol utama baru aktif kalau namanya tidak kosong
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    /// <summary>Konfirmasi untuk tindakan yang tidak bisa dibatalkan, misalnya menghapus playlist.</summary>
    public static async Task<bool> ConfirmAsync(string title, string message, string primaryButton)
    {
        var dialog = Create(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, primaryButton);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Pesan dengan satu tombol OK, misalnya ringkasan impor playlist. Teksnya bisa dipilih dan disalin.</summary>
    public static async Task ShowMessageAsync(string title, string message, XamlRoot? owner = null)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new ScrollViewer
            {
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                MaxHeight = 360,
            },
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = owner ?? App.MainWindow.Content?.XamlRoot,
        };
        await dialog.ShowAsync();
    }

    /// <summary>
    /// Sebagian lagu sudah ada di playlist: true = tetap tambahkan semuanya, false = lewati yang sudah ada (seperti
    /// Apple Music yang juga menanyakan ini).
    /// </summary>
    public static async Task<bool> AskAddDuplicatesAsync(int existing, int total, string playlistName)
    {
        string message = total == 1
            ? $"This song is already in \"{playlistName}\"."
            : $"{existing} of these {total} songs are already in \"{playlistName}\".";
        var dialog = Create("Already in Playlist", new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, "Add Anyway");
        dialog.CloseButtonText = total == 1 ? "Don't Add" : "Skip Them";
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    internal static async Task<ContentDialogResult> AskOutsideLibraryAsync(int missing, int total, string folder)
    {
        string count = total == 1 ? "1 song isn't in your library."
            : $"{missing} of {total} selected songs " + (missing == 1 ? "isn't" : "aren't") + " in your library.";
        string message = $"{count} Playlists and favourites can only include library songs.\n\n" +
            "Export the whole selection as an M3U file, or choose a folder to add to your library. " +
            "AppMus will scan all songs in that folder and its subfolders before continuing.\n\n" +
            $"You can start with this folder\n{folder}";
        var dialog = Create("Songs Outside Your Library",
            new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, "Export M3U…");
        dialog.SecondaryButtonText = "Add Folder…";
        dialog.DefaultButton = ContentDialogButton.Close;
        return await dialog.ShowAsync();
    }

    private static ContentDialog Create(string title, object content, string primaryButton) => new()
    {
        Title = title,
        Content = content,
        PrimaryButtonText = primaryButton,
        CloseButtonText = "Cancel",
        DefaultButton = ContentDialogButton.Primary,
        // Dialog WinUI 3 harus tahu jendela tempatnya tampil
        XamlRoot = App.MainWindow.Content?.XamlRoot,
    };
}
