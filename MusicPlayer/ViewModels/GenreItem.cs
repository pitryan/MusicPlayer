using MusicPlayer.Helpers;
using MusicPlayer.Library;

namespace MusicPlayer.ViewModels;

/// <summary>Satu kotak genre. Gambarnya memakai cover salah satu lagu bergenre itu.</summary>
public sealed class GenreItem : CoverItem
{
    public GenreItem(GenreSummary summary)
    {
        Summary = summary;
    }

    public GenreSummary Summary { get; }

    public string Name => Summary.Name;

    /// <summary>Contoh: "12 albums, 85 songs".</summary>
    public string CountText =>
        $"{Formatters.Count(Summary.AlbumCount, "album")}, {Formatters.Count(Summary.TrackCount, "song")}";

    protected override (string Path, int Width) CoverSource => (Summary.CoverTrackPath, AlbumItem.CoverPixelWidth);
}
