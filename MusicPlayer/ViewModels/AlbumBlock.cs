using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;

namespace MusicPlayer.ViewModels;

/// <summary>Satu album di halaman artis: cover di kiri, daftar lagunya di kanan.</summary>
public sealed class AlbumBlock : ObservableObject
{
    private ImageSource? _cover;
    private bool _coverRequested;

    public AlbumBlock(AlbumSummary summary, IReadOnlyList<Track> tracks)
    {
        Summary = summary;
        Tracks = tracks;
        Rows = tracks.Select((track, index) => new TrackRow(track, index)).ToList();
    }

    public AlbumSummary Summary { get; }

    public IReadOnlyList<Track> Tracks { get; }

    public List<TrackRow> Rows { get; }

    public string Title => Summary.Title;

    /// <summary>Contoh: "J-Pop · 2024", seperti Apple Music.</summary>
    public string Meta
    {
        get
        {
            var parts = new List<string>();
            if (Summary.Genre is { Length: > 0 } genre)
                parts.Add(genre);
            if (Summary.Year is int year)
                parts.Add(year.ToString());
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Di bawah cover, seperti Apple Music. Contoh: "9 songs, 34 minutes".</summary>
    public string SummaryText => $"{Formatters.Count(Tracks.Count, "song")}, {Formatters.LongDuration(TimeSpan.FromTicks(Tracks.Sum(t => t.Duration.Ticks)))}";

    public ImageSource? Cover
    {
        get => _cover;
        private set => SetProperty(ref _cover, value);
    }

    public async void EnsureCover()
    {
        if (_coverRequested)
            return;

        _coverRequested = true;
        await CoverCache.BindAsync(this, Summary.CoverTrackPath, AlbumItem.CoverPixelWidth, image => Cover = image);
    }
}
