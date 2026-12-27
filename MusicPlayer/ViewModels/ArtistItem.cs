using MusicPlayer.Helpers;
using MusicPlayer.Library;

namespace MusicPlayer.ViewModels;

/// <summary>Satu artis di daftar. Fotonya memakai cover album terbaru si artis, dimuat saat akan tampil.</summary>
public sealed class ArtistItem : CoverItem
{
    private const int CoverPixelWidth = 240;

    public ArtistItem(ArtistSummary summary)
    {
        Summary = summary;
    }

    public ArtistSummary Summary { get; }

    public string Name => Summary.DisplayName;

    /// <summary>Contoh: "2 albums, 15 songs".</summary>
    public string CountText =>
        $"{Formatters.Count(Summary.AlbumCount, "album")}, {Formatters.Count(Summary.TrackCount, "song")}";

    protected override (string Path, int Width) CoverSource => (Summary.CoverTrackPath, CoverPixelWidth);
}
