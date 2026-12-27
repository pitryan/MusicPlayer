using MusicPlayer.Library;

namespace MusicPlayer.ViewModels;

/// <summary>Satu kotak album di grid. Cover-nya baru dimuat saat kotaknya akan tampil di layar.</summary>
public sealed class AlbumItem : CoverItem
{
    public const int CoverPixelWidth = 360; // dua kali ukuran tampilnya, supaya tetap tajam di layar HiDPI

    public AlbumItem(AlbumSummary summary)
    {
        Summary = summary;
    }

    public AlbumSummary Summary { get; }

    public string Title => Summary.Title;

    public string Artist => Summary.DisplayArtist;

    public string YearText => Summary.Year?.ToString() ?? "";

    /// <summary>
    /// Baris kedua di bawah judul. Biasanya nama artis; di halaman artis diganti tahun (dan jenis rilis), karena
    /// artisnya sudah jelas.
    /// </summary>
    public string Subtitle
    {
        get => _subtitle ?? Artist;
        init => _subtitle = value;
    }

    private readonly string? _subtitle;

    protected override (string Path, int Width) CoverSource => (Summary.CoverTrackPath, CoverPixelWidth);
}
