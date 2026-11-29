using System.Collections.Generic;
using MusicPlayer.Library;

namespace MusicPlayer.ViewModels;

/// <summary>
/// Satu baris di halaman Device: satu album (lagu library), satu folder (lagu yang hanya ada di perangkat), atau satu
/// playlist. Yang dipilih pengguna dikerjakan bersama.
/// </summary>
public sealed class DeviceRow
{
    public required string Title { get; init; }

    public string Subtitle { get; init; } = "";

    public string Detail { get; init; } = "";

    /// <summary>Lagu library di baris ini (tab Only on This PC dan Needs Update).</summary>
    public IReadOnlyList<DeviceSongState> Songs { get; init; } = [];

    /// <summary>Lagu yang hanya ada di perangkat (tab Only on Device).</summary>
    public IReadOnlyList<DeviceOnlyFile> Files { get; init; } = [];

    /// <summary>Playlist (tab Playlists).</summary>
    public PlaylistSummary? Playlist { get; init; }
}
