using Microsoft.UI.Xaml;
using MusicPlayer.Helpers;
using MusicPlayer.Library;

namespace MusicPlayer.ViewModels;

/// <summary>Satu lagu di halaman Quality Check: format di file, dan kesimpulan dari isinya.</summary>
public sealed class QualityRow : CoverItem
{
    private const int CoverPixelWidth = 80;

    public QualityRow(Track track, QualityReport report)
    {
        Track = track;
        Report = report;
        IsSuspicious = Formatters.IsSuspicious(report, track);
        VerdictText = Formatters.SourceVerdictText(report, track);
        // Bit tambalan disebut di kesimpulan, karena tidak terlihat di grafik
        if (track.BitsPerSample >= 24 && !report.IsFloat && report.EffectiveBits is <= 16)
            VerdictText += " · only 16 bits used";
    }

    public Track Track { get; }

    /// <summary>Ringkasan tanpa spektrum (spektrum diambil saat barisnya dipilih).</summary>
    public QualityReport Report { get; }

    public bool IsSuspicious { get; }

    public string Title => Track.DisplayTitle;

    public string Subtitle => $"{Track.DisplayArtist} — {Track.DisplayAlbum}";

    /// <summary>Format yang tertulis di file, misalnya "24-bit 96 kHz FLAC".</summary>
    public string FormatText => AudioQuality.Describe(Track).Detail;

    public string VerdictText { get; }

    public Visibility SuspiciousVisibility => IsSuspicious ? Visibility.Visible : Visibility.Collapsed;

    public Visibility NormalVisibility => IsSuspicious ? Visibility.Collapsed : Visibility.Visible;

    protected override (string Path, int Width) CoverSource => (Track.FilePath, CoverPixelWidth);
}
