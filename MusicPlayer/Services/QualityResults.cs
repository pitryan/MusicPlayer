using System;
using System.Collections.Generic;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

/// <summary>Ringkasan Quality Check dalam urutan library. Hanya lagu yang berubah yang dihitung ulang.</summary>
internal sealed class QualityResults
{
    private readonly Dictionary<string, (Track Track, QualityReport? Report)> _songs = new(StringComparer.OrdinalIgnoreCase);

    public QualityResults(IEnumerable<Track> tracks, IReadOnlyDictionary<string, QualityReport> reports)
    {
        foreach (var track in tracks)
        {
            var report = reports.GetValueOrDefault(track.FilePath)?.WithoutSpectrum();
            _songs.Add(track.FilePath, (track, report));
            Count(track, report, 1);
        }
    }

    public int CheckedCount { get; private set; }
    public int Pending { get; private set; }
    public int Upsampled { get; private set; }
    public int Lossy { get; private set; }
    public int Padded { get; private set; }

    public IEnumerable<(Track Track, QualityReport Report)> CheckedSongs
    {
        get
        {
            foreach (var (track, report) in _songs.Values)
                if (report is not null)
                    yield return (track, report);
        }
    }

    public bool Update(Track track, QualityReport report)
    {
        // Badge juga dapat memeriksa file dari luar library atau versi lama yang masih diputar.
        if (!_songs.TryGetValue(track.FilePath, out var old) || old.Track.FileSize != track.FileSize
            || old.Track.ModifiedUtcTicks != track.ModifiedUtcTicks)
            return false;

        Count(old.Track, old.Report, -1);
        _songs[track.FilePath] = (old.Track, report.WithoutSpectrum());
        Count(old.Track, report, 1);
        return true;
    }

    private void Count(Track track, QualityReport? report, int delta)
    {
        if (!AudioQuality.IsLossless(track))
            return;
        if (report is null)
        {
            Pending += delta;
            return;
        }
        CheckedCount += delta;
        if (report.Verdict == SourceVerdict.Upsampled)
            Upsampled += delta;
        if (report.Verdict is SourceVerdict.LikelyLossy or SourceVerdict.LimitedBandwidth)
            Lossy += delta;
        if (report.HasPaddedBits(track.BitsPerSample))
            Padded += delta;
    }
}
