using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;

namespace MusicPlayer.ViewModels;

/// <summary>
/// Satu kotak di All Playlists. Cover-nya seperti Apple Music: mozaik 2×2 kalau isinya dari 4 album atau lebih,
/// cover album pertama kalau kurang, dan bintang merah untuk Favourite Songs. Cover baru dimuat saat kotaknya tampil.
/// </summary>
public sealed class PlaylistItem : ObservableObject
{
    private const int CoverPixelWidth = 360; // dua kali ukuran tampilnya (180 px)

    private readonly ArtworkThumbnail<ImageSource>?[] _covers = new ArtworkThumbnail<ImageSource>?[4];

    public PlaylistItem(PlaylistSummary summary)
    {
        Summary = summary;
        Name = summary.Name;
        CountText = Formatters.Count(summary.TrackCount, "song");
    }

    private PlaylistItem(int favouriteCount)
    {
        Name = "Favourite Songs";
        CountText = Formatters.Count(favouriteCount, "song");
    }

    public static PlaylistItem Favourites(int count) => new(count);

    /// <summary>Null untuk Favourite Songs.</summary>
    public PlaylistSummary? Summary { get; }

    public string Name { get; }

    public string CountText { get; }

    private int CoverCount => Summary?.CoverTrackPaths.Count ?? 0;

    public Visibility StarVisibility => Summary is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MosaicVisibility => CoverCount >= 4 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SingleVisibility => CoverCount is >= 1 and < 4 ? Visibility.Visible : Visibility.Collapsed;

    public ImageSource? Cover1 => GetCover(0, nameof(Cover1));
    public ImageSource? Cover2 => GetCover(1, nameof(Cover2));
    public ImageSource? Cover3 => GetCover(2, nameof(Cover3));
    public ImageSource? Cover4 => GetCover(3, nameof(Cover4));

    private ImageSource? GetCover(int index, string property)
    {
        if (Summary is null || CoverCount == 0 || (index != 0 && CoverCount < 4))
            return null;

        int pixels = CoverCount >= 4 ? CoverPixelWidth / 2 : CoverPixelWidth;
        var cover = _covers[index] ??= CoverCache.Thumbnail(Summary.CoverTrackPaths[index], pixels,
            () => OnPropertyChanged(property));
        return cover.Get();
    }

    public void EnsureCovers()
    {
        _ = Cover1;
        if (CoverCount >= 4)
        {
            _ = Cover2;
            _ = Cover3;
            _ = Cover4;
        }
    }
}
