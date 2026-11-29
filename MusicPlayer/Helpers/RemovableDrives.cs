using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI.Dispatching;
using MusicPlayer.Library;

namespace MusicPlayer.Helpers;

/// <summary>Drive lepas yang tersambung: pemutar portabel dalam mode USB drive, atau kartu SD di card reader.</summary>
public sealed record RemovableDrive(string Root, string Label, long TotalBytes, long FreeBytes, bool HasSyncNote)
{
    /// <summary>"Echo Mini (E:)", atau "Removable drive (E:)" kalau drive-nya tidak berlabel.</summary>
    public string DisplayName => $"{(Label.Length > 0 ? Label : "Removable drive")} ({Root.TrimEnd('\\')})";

    /// <summary>Nama untuk kalimat: label drive-nya, atau "the device".</summary>
    public string ShortName => Label.Length > 0 ? Label : "the device";
}

/// <summary>
/// Daftar drive lepas, dan pemberitahuan saat ada yang dicolok atau dicabut (WM_DEVICECHANGE di jendela utama, lihat
/// MainWindow). Pemutar yang tersambung sebagai perangkat media (MTP) tidak punya huruf drive, jadi tidak muncul di sini.
/// </summary>
public static class RemovableDrives
{
    public const uint WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;

    private static DispatcherQueueTimer? _debounce;

    /// <summary>Drive dicolok atau dicabut. Dipicu di UI thread, sekali untuk beberapa pesan beruntun.</summary>
    public static event EventHandler? Changed;

    /// <summary>Dipanggil MainWindow untuk setiap WM_DEVICECHANGE.</summary>
    public static void OnDeviceChange(IntPtr wParam)
    {
        int kind = (int)wParam;
        if (kind is not (DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE))
            return;

        if (_debounce is null)
        {
            _debounce = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _debounce.Interval = TimeSpan.FromMilliseconds(800);
            _debounce.IsRepeating = false;
            _debounce.Tick += (_, _) => Changed?.Invoke(null, EventArgs.Empty);
        }
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>Drive lepas yang siap dipakai. Drive yang pernah di-sync (punya catatan sync) didahulukan.</summary>
    public static IReadOnlyList<RemovableDrive> GetDrives()
    {
        var drives = new List<RemovableDrive>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Removable || !drive.IsReady)
                    continue;
                string root = drive.RootDirectory.FullName;
                drives.Add(new RemovableDrive(root, drive.VolumeLabel.Trim(), drive.TotalSize, drive.AvailableFreeSpace,
                    File.Exists(Path.Combine(root, DeviceManifest.FileName))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Dicabut tepat saat dibaca
            }
        }
        return drives.OrderByDescending(d => d.HasSyncNote).ThenBy(d => d.Root, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
