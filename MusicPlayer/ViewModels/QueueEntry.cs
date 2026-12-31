using MusicPlayer.Helpers;
using MusicPlayer.Library;

namespace MusicPlayer.ViewModels;

/// <summary>
/// Satu lagu di antrean Playing Next. Sengaja berupa objek tersendiri (bukan Track langsung),
/// supaya lagu yang sama bisa masuk antrean dua kali dan tetap bisa digeser atau dihapus satu per satu.
/// </summary>
public sealed class QueueEntry : CoverItem, IQueueEntry
{
    private const int CoverPixelWidth = 96;

    public QueueEntry(Track track)
    {
        Track = track;
    }

    public Track Track { get; private set; }

    /// <summary>Lagu tambahan dari Autoplay (bukan antrean sendiri); tampil sedikit redup, seperti Apple Music.</summary>
    public bool IsAutoplay { get; init; }

    public double ItemOpacity => IsAutoplay ? 0.6 : 1;

    /// <summary>Data lagu baru setelah tag-nya diedit; judul dan artis di panel antrean ikut berubah.</summary>
    public void UpdateTrack(Track track)
    {
        bool moved = !string.Equals(Track.FilePath, track.FilePath, System.StringComparison.OrdinalIgnoreCase);
        Track = track;
        if (moved)
            ResetCover();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(DurationText));
    }

    public string Title => Track.DisplayTitle;

    public string Subtitle => IsAutoplay
        ? $"Autoplay · {Track.DisplayArtist} — {Track.DisplayAlbum}"
        : $"{Track.DisplayArtist} — {Track.DisplayAlbum}";

    public string DurationText => Formatters.Time(Track.Duration);

    protected override (string Path, int Width) CoverSource => (Track.FilePath, CoverPixelWidth);
}
