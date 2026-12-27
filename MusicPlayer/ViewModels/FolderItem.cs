using MusicPlayer.Helpers;
using MusicPlayer.Library;

namespace MusicPlayer.ViewModels;

/// <summary>Satu subfolder di halaman folder. Gambarnya memakai cover lagu pertama di dalam folder itu.</summary>
public sealed class FolderItem : CoverItem
{
    public FolderItem(FolderSummary summary)
    {
        Summary = summary;
    }

    public FolderSummary Summary { get; }

    public string Name => Summary.Name;

    public string CountText => Formatters.Count(Summary.TrackCount, "song");

    protected override (string Path, int Width) CoverSource => (Summary.CoverTrackPath, AlbumItem.CoverPixelWidth);
}

/// <summary>Satu bagian di jalur folder (breadcrumb), misalnya "music" › "Japan" › "YOASOBI".</summary>
public sealed record FolderCrumb(string Name, string Path)
{
    // BreadcrumbBar menampilkan teks dari ToString()
    public override string ToString() => Name;
}
