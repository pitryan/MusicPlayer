namespace MusicPlayer.Library;

/// <summary>
/// Nama dan jenis untuk navigasi tanpa membaca lagu atau mengevaluasi aturan.
/// </summary>
public sealed record PlaylistHeader(long Id, string Name, bool IsSmart);

/// <summary>
/// Ringkasan satu playlist untuk grid All Playlists dan Device Sync. <see cref="CoverTrackPaths"/> berisi paling banyak
/// 4 lagu dari album yang berbeda, untuk cover mozaik.
/// </summary>
public sealed record PlaylistSummary(
    long Id, string Name, int TrackCount, TimeSpan Duration, IReadOnlyList<string> CoverTrackPaths, DateTime ModifiedUtc)
{
    /// <summary>Smart playlist: isinya lagu yang cocok dengan aturannya (lihat SmartPlaylists), bukan lagu yang ditambahkan sendiri.</summary>
    public bool IsSmart { get; init; }
}

/// <summary>Satu isi playlist. <see cref="ItemId"/> membedakan lagu yang sama yang dimasukkan lebih dari sekali.</summary>
public sealed record PlaylistEntry(long ItemId, Track Track);
