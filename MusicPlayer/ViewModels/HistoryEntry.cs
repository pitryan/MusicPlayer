using System;
using MusicPlayer.Helpers;
using MusicPlayer.Library;

namespace MusicPlayer.ViewModels;

/// <summary>Satu baris di tab History: lagu yang pernah diputar dan kapan.</summary>
public sealed class HistoryEntry : CoverItem
{
    private const int CoverPixelWidth = 96;

    public HistoryEntry(PlayRecord record)
    {
        Track = record.Track;
        PlayedText = Formatters.PlayedAt(record.PlayedUtc);
    }

    public Track Track { get; }

    public string Title => Track.DisplayTitle;

    public string Subtitle => $"{Track.DisplayArtist} — {Track.DisplayAlbum}";

    /// <summary>Contoh: "14:05", "Yesterday 21:30", atau "12 Oct".</summary>
    public string PlayedText { get; }

    protected override (string Path, int Width) CoverSource => (Track.FilePath, CoverPixelWidth);
}
