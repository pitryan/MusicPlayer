using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Library;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace MusicPlayer.Helpers;

/// <summary>
/// Send to Device: sync playlist ke pemutar portabel atau kartu SD yang dipilih pengguna (lihat DeviceCopy). Isi perangkat
/// dibaca lebih dulu, lalu ringkasannya ditampilkan: lagu yang sudah ada tidak disalin lagi, dan cover di salinan lagu bisa
/// dikecilkan supaya tampil di pemutarnya. Terakhir, playlist .m3u ditulis di root perangkat.
/// </summary>
public static class DeviceSender
{
    internal const string ResizeCoversKey = "DeviceResizeCovers";
    private const float JpegQuality = 0.9f;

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
        var libraryFolders = App.Database.GetFolders();

        // Pemutar yang tersambung sebagai perangkat media (MTP), bukan sebagai drive, tidak punya path
        if (string.IsNullOrWhiteSpace(root))
        {
            await Dialogs.ShowMessageAsync("Can't Use This Device",
                "This device isn't connected as a drive. On the player, choose USB mass storage (or \"USB drive\") mode, then try again.");
            return;
        }
        if (DeviceCopy.IsInsideLibrary(root, libraryFolders))
        {
            await Dialogs.ShowMessageAsync("Choose Your Device",
                $"\"{root}\" is part of your library. Choose the drive of your portable player or SD card instead.");
            return;
        }

        // 1. Membaca isi perangkat (pertama kali beberapa detik; berikutnya hanya lagu yang baru atau berubah)
        var manifest = new DeviceManifest();
        DeviceCopyPlan? plan = null;
        var reading = new ProgressDialog("Reading Device", "Checking which songs are already on the device…");
        string? error = await reading.RunAsync(async (token, _) =>
        {
            plan = await Task.Run(() =>
            {
                manifest = DeviceManifest.Load(root);
                DeviceCopy.RefreshIndex(root, manifest, null, token);
                // Riwayat pindah dari Organize Files: salinan lagu yang dipindah di PC tidak disalin dobel
                return DeviceCopy.Plan(tracks, libraryFolders, root, manifest, App.Database.GetPathMoves());
            }, token);
        });
        if (error is not null || plan is null)
        {
            if (error is { Length: > 0 })
                await Dialogs.ShowMessageAsync("Couldn't Read the Device", error);
            return;
        }

        // 2. Ringkasan, dan persetujuan untuk mengecilkan cover
        if (await ConfirmAsync(plan, root) is not { } resizeCovers)
            return;

        if (FreeSpace(root) is { } free && plan.BytesToCopy > free)
        {
            await Dialogs.ShowMessageAsync("Not Enough Space",
                $"These songs need {Formatters.FileSize(plan.BytesToCopy)}, but \"{root}\" only has {Formatters.FileSize(free)} free.");
            return;
        }

        // 3. Gunakan verifikasi yang sama dengan halaman Device, tanpa memindah salinan lama.
        var state = DeviceSync.FromPlaylistPlan(plan, manifest, libraryFolders);
        var copying = new ProgressDialog("Sending to Device", "Checking songs and lyrics…");
        var message = new StringBuilder();
        error = await copying.RunAsync(async (token, dialog) =>
        {
            var progress = new Progress<DeviceCopyProgress>(p => dialog.Show(
                $"Copying {p.FileNumber} of {p.FileCount} · {Formatters.FileSize(p.BytesDone)} of {Formatters.FileSize(p.BytesTotal)}",
                p.FileName, p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : 0));
            var result = await Task.Run(async () =>
            {
                var result = await DeviceSync.SendAsync(state, state.Songs, resizeCovers ? ShrinkCoverAsync : null,
                    progress, token, includeNewLyrics: true);
                if (plan.ToCopy.Count == 0)
                    manifest.Save(root);
                var saved = await new DevicePlaylistWriter(state, result).WriteAsync(name, tracks, token);
                return (Send: result, Saved: saved);
            }, token);

            if (result.Send.Copied > 0)
                message.Append($"{Formatters.Count(result.Send.Copied, "song")} copied. ");
            message.Append(result.Saved.Path is { } path
                ? $"Playlist saved as \"{Path.GetFileName(path)}\"."
                : "No songs could be confirmed on the device. The playlist wasn't written.");
            AppendDetails(message, result.Send, result.Saved.Omitted, result.Saved.KeptOld);
        });

        if (error == "")
            await Dialogs.ShowMessageAsync("Sending Stopped",
                "Songs that finished copying stay on the device. Send the playlist again to copy the rest and save the playlist.");
        else if (error is not null)
            await Dialogs.ShowMessageAsync("Couldn't Send to Device", error);
        else
            await Dialogs.ShowMessageAsync("Send to Device", message.ToString());
    }

    internal static void AppendDetails(StringBuilder message, DeviceSendResult result, int omitted = 0, int keptOld = 0)
    {
        if (result.Skipped.Count > 0)
            message.Append($" {Formatters.Count(result.Skipped.Count, "song")} skipped.");
        if (result.LyricsConflicts.Count > 0)
            message.Append($" Different lyrics kept unchanged for {Formatters.Count(result.LyricsConflicts.Count, "song")}. Check {Path.GetFileName(result.LyricsConflicts[0])} before retrying.");
        if (result.Rejected.Count > 0)
            message.Append($" {Formatters.Count(result.Rejected.Count, "song")} failed verification and will be retried next time.");
        if (omitted > 0)
            message.Append($" {Formatters.Count(omitted, "song")} left out of playlists.");
        if (keptOld > 0)
            message.Append($" Previous versions used for {Formatters.Count(keptOld, "song")}.");
        if (result.Covers is { } covers && covers.Compatible + covers.Resized + covers.ToReview.Count > 0)
            message.Append(' ').Append(DescribeCovers(covers));
    }

    internal static string DescribeCovers(DeviceCoverReport covers) =>
        $"Covers: {covers.Compatible} already compatible, {covers.Resized} resized, {covers.ToReview.Count} to check."
        + (covers.ToReview.Count > 0 ? $" Check {Path.GetFileName(covers.ToReview[0])}." : "");

    /// <summary>Ringkasan sebelum menyalin. Hasilnya pilihan "Resize covers", atau null kalau dibatalkan.</summary>
    private static async Task<bool?> ConfirmAsync(DeviceCopyPlan plan, string root)
    {
        var lines = new StringBuilder();
        lines.Append($"Already on the device: {Formatters.Count(plan.SongsOnDevice, "song")}");
        if (plan.SongsToCopy > 0)
            lines.Append($"\nTo copy: {Formatters.Count(plan.SongsToCopy, "song")}");
        if (plan.SongsChanged > 0)
            lines.Append($"\nChanged on this PC, copied again: {Formatters.Count(plan.SongsChanged, "song")}");
        if (plan.ToCopy.Count > 0)
            lines.Append($"\nSize: {Formatters.FileSize(plan.BytesToCopy)}" + (FreeSpace(root) is { } free ? $" ({Formatters.FileSize(free)} free)" : ""));
        if (plan.SongsMissing > 0)
            lines.Append($"\nNot found on this PC: {Formatters.Count(plan.SongsMissing, "song")}");
        if (plan.Conflicts.Count > 0)
        {
            // Tempat salinannya sudah berisi file lain: file itu tidak ditimpa, dan lagunya dilewati
            lines.Append($"\nSkipped, another file is already in its place: {Formatters.Count(plan.Conflicts.Count, "song")}");
            foreach (string path in plan.Conflicts.Take(3))
                lines.Append($"\n   {path}");
            if (plan.Conflicts.Count > 3)
                lines.Append($"\n   and {plan.Conflicts.Count - 3} more");
        }

        var panel = new StackPanel { Spacing = 12, Width = 380 };
        panel.Children.Add(new TextBlock { Text = lines.ToString(), TextWrapping = TextWrapping.Wrap });

        CheckBox? resize = null;
        if (plan.ToCopy.Count > 0)
        {
            resize = new CheckBox
            {
                Content = new TextBlock
                {
                    Text = $"Resize covers for the device: a {DeviceCover.MaxSide} px JPEG that portable players can show. Only the copies change; your library stays as it is.",
                    TextWrapping = TextWrapping.Wrap,
                },
                IsChecked = AppSettings.Get(ResizeCoversKey, true),
            };
            panel.Children.Add(resize);
        }

        var dialog = new ContentDialog
        {
            Title = "Send to Device",
            Content = panel,
            PrimaryButtonText = plan.ToCopy.Count > 0 ? "Copy" : "Save Playlist",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = App.MainWindow.Content?.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return null;

        bool chosen = resize?.IsChecked == true;
        if (resize is not null)
            AppSettings.Set(ResizeCoversKey, chosen);
        return chosen;
    }

    /// <summary>
    /// Cover baru untuk salinan di perangkat: JPEG baseline (enkoder JPEG Windows tidak menulis progressive), sisi terpanjang
    /// paling besar 500 px dengan perbandingan sisi yang sama. Null kalau gambarnya tidak bisa dibaca: cover dibiarkan.
    /// </summary>
    internal static async Task<byte[]?> ShrinkCoverAsync(byte[] image)
    {
        try
        {
            using var input = new InMemoryRandomAccessStream();
            await input.WriteAsync(image.AsBuffer());
            input.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(input);

            // BitmapTransform mengecilkan gambar dalam orientasi tersimpannya, lalu memutarnya menurut tag EXIF. Jadi ukurannya
            // dihitung dari ukuran tersimpan, dan hasilnya bertukar lebar-tinggi kalau gambar diputar 90°.
            var (width, height) = DeviceCover.FitSize((int)decoder.PixelWidth, (int)decoder.PixelHeight);
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)width,
                ScaledHeight = (uint)height,
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            if (decoder.OrientedPixelWidth != decoder.PixelWidth)
                (width, height) = (height, width);

            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output,
                new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(JpegQuality, Windows.Foundation.PropertyType.Single) });
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96,
                pixels.DetachPixelData());
            await encoder.FlushAsync();

            output.Seek(0);
            using var result = new MemoryStream();
            await output.AsStreamForRead().CopyToAsync(result);
            return result.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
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

    /// <summary>Dialog dengan teks kemajuan, progress bar, dan tombol Cancel, selama sebuah pekerjaan berjalan.</summary>
    private sealed class ProgressDialog
    {
        private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _detail = new()
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SecondaryTextBrush"],
        };
        private readonly ProgressBar _bar = new() { Maximum = 1, IsIndeterminate = true, Margin = new Thickness(0, 8, 0, 0) };
        private readonly ContentDialog _dialog;

        public ProgressDialog(string title, string status)
        {
            _status.Text = status;
            _dialog = new ContentDialog
            {
                Title = title,
                Content = new StackPanel { Spacing = 4, Width = 360, Children = { _status, _detail, _bar } },
                CloseButtonText = "Cancel",
                XamlRoot = App.MainWindow.Content?.XamlRoot,
            };
        }

        public void Show(string status, string detail, double fraction)
        {
            _status.Text = status;
            _detail.Text = detail;
            _bar.IsIndeterminate = false;
            _bar.Value = fraction;
        }

        /// <summary>Null kalau berhasil, "" kalau dibatalkan, atau pesan error-nya.</summary>
        public async Task<string?> RunAsync(Func<CancellationToken, ProgressDialog, Task> work)
        {
            // Tidak di-dispose: tombol Cancel bisa saja ditekan tepat saat dialog sedang ditutup
            var cancel = new CancellationTokenSource();
            bool finished = false;
            _dialog.Closing += (_, _) =>
            {
                if (!finished)
                    cancel.Cancel(); // tombol Cancel atau Esc
            };

            var shown = _dialog.ShowAsync();
            string? result = null;
            try
            {
                await work(cancel.Token, this);
            }
            catch (OperationCanceledException)
            {
                result = "";
            }
            catch (Exception ex)
            {
                // Misalnya perangkat dicabut atau penuh, atau path yang tidak bisa dipakai. Apa pun error-nya, dialog harus
                // tertutup lagi: dialog yang tertinggal menghalangi seluruh jendela.
                result = ex.Message.Length > 0 ? ex.Message : ex.GetType().Name;
            }
            finally
            {
                finished = true;
                _dialog.Hide();
            }

            await shown; // dialog berikutnya baru boleh tampil setelah yang ini tertutup
            return result;
        }
    }
}
