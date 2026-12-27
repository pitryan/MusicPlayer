using Microsoft.UI.Xaml.Media;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;

namespace MusicPlayer.ViewModels;

/// <summary>Baris koleksi yang tetap ada saat kotak gambarnya didaur ulang oleh WinUI.</summary>
public abstract class CoverItem : ObservableObject
{
    private ArtworkThumbnail<ImageSource>? _thumbnail;

    protected abstract (string Path, int Width) CoverSource { get; }

    public ImageSource? Cover
    {
        get
        {
            if (_thumbnail is null)
            {
                var (path, width) = CoverSource;
                if (string.IsNullOrEmpty(path))
                    return null;
                _thumbnail = CoverCache.Thumbnail(path, width, () => OnPropertyChanged(nameof(Cover)));
            }
            return _thumbnail.Get();
        }
    }

    // ContainerContentChanging bisa mendahului pembacaan oleh x:Bind.
    public void EnsureCover() => _ = Cover;

    protected void ResetCover()
    {
        if (_thumbnail is null)
            return;
        CoverCache.Unbind(_thumbnail);
        _thumbnail = null;
        OnPropertyChanged(nameof(Cover));
    }
}
