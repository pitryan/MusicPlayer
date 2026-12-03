using Microsoft.UI.Xaml;

namespace MusicPlayer.ViewModels;

/// <summary>Satu file di pratinjau MusicBrainz: lagu rilis yang dipasangkan dengannya, atau tidak ada.</summary>
public sealed class MbMatchRow(string fileName, string matchText, bool isMatched, string? moveText = null)
{
    public string FileName { get; } = fileName;

    /// <summary>
    /// Tempat file ini setelah disimpan, kalau file-nya ikut dipindah: misalnya "→ 01 夜に駆ける.flac" atau "Stays where it is".
    /// Kosong kalau file tidak dipindah.
    /// </summary>
    public string MoveText { get; } = moveText ?? "";

    public Visibility MoveVisibility { get; } = string.IsNullOrEmpty(moveText) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Contoh: "1.2  Passion at 25:00 (4:04)", atau "No match – this song won't be changed".</summary>
    public string MatchText { get; } = matchText;

    public Visibility MatchedVisibility { get; } = isMatched ? Visibility.Visible : Visibility.Collapsed;

    public Visibility UnmatchedVisibility { get; } = isMatched ? Visibility.Collapsed : Visibility.Visible;
}
