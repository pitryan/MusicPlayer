using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Library;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace MusicPlayer.Helpers;

/// <summary>
/// Send to Device: menyalin lagu-lagu playlist ke pemutar portabel atau kartu SD yang dipilih pengguna (lihat DeviceCopy), lalu
/// menulis playlist .m3u di folder itu dengan path relatif, supaya pemutarnya langsung bisa memutar playlist tersebut. Dikirim
/// lagi nanti, hanya lagu yang baru atau berubah yang disalin.
/// </summary>
public static class DeviceSender
{
    public static async Task SendAsync(string name, IReadOnlyList<Track> tracks)
    {
        // SettingsIdentifier: picker berikutnya dibuka lagi di perangkat yang terakhir dipilih
        var picker = new FolderPicker
        {
            SettingsIdentifier = "SendToDevice",
            SuggestedStartLocation = PickerLocationId.ComputerFolder,
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
        if (await picker.PickSingleFolderAsync() is not { } folder)
            return;
        string root = folder.Path;

        DeviceCopyPlan plan;
        try
        {
            var libraryFolders = App.Database.GetFolders();
            plan = await Task.Run(() => DeviceCopy.Plan(tracks.Select(t => t.FilePath), libraryFolders, root));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync("Couldn't Send to Device", ex.Message);
            return;
        }

        if (FreeSpace(root) is { } free && plan.BytesToCopy > free)
        {
            await Dialogs.ShowMessageAsync("Not Enough Space",
                $"These songs need {Formatters.FileSize(plan.BytesToCopy)}, but \"{root}\" only has {Formatters.FileSize(free)} free.");
            return;
        }

        if (plan.FilesToCopy > 0 && !await CopyWithProgressAsync(plan))
            return;

        M3uExport export;
        string playlistPath = Path.Combine(root, PlaylistFiles.SafeFileName(name) + ".m3u");
        try
        {
            // .m3u dan UTF-8 tanpa BOM: dikenali pemutar portabel seperti FiiO/SNOWSKY Echo Mini
            export = await Task.Run(() => M3uPlaylist.Export(tracks, name, root));
            await File.WriteAllTextAsync(playlistPath, export.Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync("Couldn't Write the Playlist", $"The songs were copied, but the playlist wasn't: {ex.Message}");
            return;
        }

        int copied = plan.Songs - plan.SongsAlreadyThere;
        var message = new StringBuilder();
        message.Append(copied switch
        {
            0 => "All songs were already on the device.",
            1 => "1 song was copied.",
            _ => $"{copied} songs were copied.",
        });
        if (copied > 0 && plan.SongsAlreadyThere > 0)
            message.Append($" {Formatters.Count(plan.SongsAlreadyThere, "song")} already there {(plan.SongsAlreadyThere == 1 ? "was" : "were")} skipped.");
        message.Append($"\n\nPlaylist saved as \"{Path.GetFileName(playlistPath)}\".");
        if (tracks.Count > plan.Songs)
            message.Append($"\n\n{Formatters.Count(tracks.Count - plan.Songs, "song")} couldn't be found on this PC and {(tracks.Count - plan.Songs == 1 ? "was" : "were")} left out.");
        await Dialogs.ShowMessageAsync("Sent to Device", message.ToString());
    }

    /// <summary>Menyalin sambil menampilkan kemajuannya. False kalau dibatalkan atau gagal (pesannya sudah ditampilkan).</summary>
    private static async Task<bool> CopyWithProgressAsync(DeviceCopyPlan plan)
    {
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var file = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"],
        };
        var bar = new ProgressBar { Maximum = 1, Margin = new Thickness(0, 8, 0, 0) };
        var dialog = new ContentDialog
        {
            Title = "Sending to Device",
            Content = new StackPanel { Spacing = 4, Width = 360, Children = { status, file, bar } },
            CloseButtonText = "Cancel",
            XamlRoot = App.MainWindow.Content?.XamlRoot,
        };

        using var cancel = new CancellationTokenSource();
        bool finished = false;
        dialog.Closing += (_, _) =>
        {
            if (!finished)
                cancel.Cancel(); // tombol Cancel atau Esc
        };

        var progress = new Progress<DeviceCopyProgress>(p =>
        {
            status.Text = $"Copying {p.FileNumber} of {p.FileCount} · {Formatters.FileSize(p.BytesDone)} of {Formatters.FileSize(p.BytesTotal)}";
            file.Text = p.FileName;
            bar.Value = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : 0;
        });

        var shown = dialog.ShowAsync();
        string? error = null;
        bool cancelled = false;
        try
        {
            await Task.Run(() => DeviceCopy.CopyAsync(plan, progress, cancel.Token));
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message; // misalnya perangkat dicabut, atau penuh
        }

        finished = true;
        dialog.Hide();
        await shown; // dialog berikutnya baru boleh tampil setelah yang ini tertutup

        if (cancelled)
        {
            await Dialogs.ShowMessageAsync("Sending Stopped",
                "Songs that finished copying stay on the device. Send the playlist again to copy the rest and save the playlist.");
            return false;
        }
        if (error is not null)
        {
            await Dialogs.ShowMessageAsync("Couldn't Send to Device", error);
            return false;
        }
        return true;
    }

    private static long? FreeSpace(string folder)
    {
        try
        {
            return Path.GetPathRoot(folder) is { Length: > 0 } drive ? new DriveInfo(drive).AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // tidak diketahui: dicoba saja, error "disk full" ditampilkan kalau memang penuh
        }
    }
}
