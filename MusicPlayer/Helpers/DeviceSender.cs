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
    private const double JpegQuality = 0.9;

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

        // 3. Menyalin. Catatan perangkat disimpan juga kalau dibatalkan atau gagal, supaya lagu yang sudah tersalin dikenali.
        if (plan.ToCopy.Count > 0)
        {
            var copying = new ProgressDialog("Sending to Device", "");
            error = await copying.RunAsync(async (token, dialog) =>
            {
                var progress = new Progress<DeviceCopyProgress>(p => dialog.Show(
                    $"Copying {p.FileNumber} of {p.FileCount} · {Formatters.FileSize(p.BytesDone)} of {Formatters.FileSize(p.BytesTotal)}",
                    p.FileName, p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : 0));
                try
                {
                    await Task.Run(() => DeviceCopy.CopyAsync(plan, manifest, resizeCovers ? ShrinkCoverAsync : null, progress, token), token);
                }
                finally
                {
                    TrySave(manifest, root);
                }
            });

            if (error == "")
            {
                await Dialogs.ShowMessageAsync("Sending Stopped",
                    "Songs that finished copying stay on the device. Send the playlist again to copy the rest and save the playlist.");
                return;
            }
            if (error is not null)
            {
                await Dialogs.ShowMessageAsync("Couldn't Send to Device", error);
                return;
            }
        }
        else
        {
            TrySave(manifest, root);
        }

        // 4. Playlist .m3u di root perangkat, UTF-8 tanpa BOM: dikenali pemutar portabel (diuji dengan FiiO/SNOWSKY Echo Mini)
        string playlistPath = Path.Combine(root, PlaylistFiles.SafeFileName(name) + ".m3u");
        try
        {
            string text = M3uPlaylist.WriteForDevice(plan.Playlist, name, root);
            await File.WriteAllTextAsync(playlistPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync("Couldn't Write the Playlist", $"The songs are on the device, but the playlist wasn't saved: {ex.Message}");
            return;
        }

        int copied = plan.SongsToCopy + plan.SongsChanged;
        var message = new StringBuilder();
        message.Append(copied == 0 ? "All songs were already on the device." : $"{Formatters.Count(copied, "song")} copied.");
        if (copied > 0 && plan.SongsOnDevice > 0)
            message.Append($" {Formatters.Count(plan.SongsOnDevice, "song")} already on the device {(plan.SongsOnDevice == 1 ? "was" : "were")} skipped.");
        message.Append($"\n\nPlaylist saved as \"{Path.GetFileName(playlistPath)}\".");
        if (plan.SongsMissing > 0)
            message.Append($"\n\n{Formatters.Count(plan.SongsMissing, "song")} couldn't be found on this PC and {(plan.SongsMissing == 1 ? "was" : "were")} left out.");
        await Dialogs.ShowMessageAsync("Sent to Device", message.ToString());
    }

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

    private static void TrySave(DeviceManifest manifest, string root)
    {
        try
        {
            manifest.Save(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Perangkat dicabut: lain kali isinya dibaca ulang dari tag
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
