using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

/// <summary>
/// Memeriksa kualitas sumber lagu (hi-res asli, hasil upsampling, atau dari sumber lossy) dengan QualityAnalyzer, dan
/// menyimpan hasilnya di database. Bisa per lagu (popup badge kualitas) atau seluruh library di latar belakang
/// (halaman Quality Check). Dipakai bersama lewat App.QualityChecks.
/// </summary>
public sealed partial class QualityCheckService
{
    private readonly LibraryDatabase _database;
    private readonly Func<string, QualityReport> _analyze;
    // Hanya grafik terakhir yang diminta pengguna. Scan tidak mengisi cache dengan semua lagu.
    private (string Path, FileStamp Stamp, QualityReport Report)? _last;
    private CancellationTokenSource? _scan;

    public QualityCheckService(LibraryDatabase database, Func<string, QualityReport> analyze)
    {
        _database = database;
        _analyze = analyze;
    }

    /// <summary>Ringkasan lagu yang selesai diperiksa, dipicu di UI thread setelah disimpan.</summary>
    public event EventHandler<(Track Track, QualityReport Report)>? Checked;

    public event EventHandler? ScanProgressChanged;

    public bool IsScanning => _scan is not null;
    public int ScanDone { get; private set; }
    public int ScanTotal { get; private set; }
    public int ScanFailed { get; private set; }

    private static FileStamp StampOf(Track track) => new(track.FileSize, track.ModifiedUtcTicks);

    /// <summary>Grafik lengkap untuk lagu terpilih, atau null jika belum ada hasil yang berlaku.</summary>
    public QualityReport? Cached(Track track)
    {
        var stamp = StampOf(track);
        if (_last is { } entry && StringComparer.OrdinalIgnoreCase.Equals(entry.Path, track.FilePath))
        {
            if (entry.Stamp == stamp)
                return entry.Report;
            _last = null;
        }

        QualityReport? report;
        try
        {
            report = _database.GetQualityReport(track.FilePath, stamp);
        }
        catch (SqliteException)
        {
            // Popup kualitas dan panel detail tetap bisa dibuka saat database tidak tersedia.
            return null;
        }
        if (report is not null)
            _last = (track.FilePath, stamp, report);
        return report;
    }

    /// <summary>Permintaan satu lagu menampilkan kegagalan decoder ke pemanggil.</summary>
    public async Task<QualityReport> AnalyzeAsync(Track track) =>
        (await AnalyzeAsync(track, skipUnreadable: false))!;

    private async Task<QualityReport?> AnalyzeAsync(Track track, bool skipUnreadable)
    {
        var report = await Task.Run(() =>
        {
            QualityReport result;
            try
            {
                result = _analyze(track.FilePath);
            }
            catch (Exception) when (skipUnreadable)
            {
                return null;
            }
            // Kegagalan database harus menghentikan scan, bukan dianggap sebagai file yang rusak.
            _database.SaveQualityReport(track.FilePath, StampOf(track), result, DateTime.UtcNow);
            return result;
        });

        if (report is not null)
        {
            if (!skipUnreadable || StringComparer.OrdinalIgnoreCase.Equals(_last?.Path, track.FilePath))
                _last = (track.FilePath, StampOf(track), report);
            Checked?.Invoke(this, (track, report.WithoutSpectrum()));
        }
        return report;
    }

    public IReadOnlyList<Track> TracksToCheck() =>
        _database.GetTracksWithoutQualityReport().Where(AudioQuality.IsLossless).ToList();

    /// <summary>Periksa lagu lossless yang belum memiliki hasil valid, satu per satu.</summary>
    public async Task ScanLibraryAsync()
    {
        if (_scan is not null)
            return;

        using var scan = new CancellationTokenSource();
        _scan = scan;
        ScanDone = ScanTotal = ScanFailed = 0;
        try
        {
            ScanProgressChanged?.Invoke(this, EventArgs.Empty);
            var todo = await Task.Run(TracksToCheck);
            ScanTotal = todo.Count;
            ScanProgressChanged?.Invoke(this, EventArgs.Empty);
            foreach (var track in todo)
            {
                if (scan.IsCancellationRequested)
                    break;
                if (await AnalyzeAsync(track, skipUnreadable: true) is null)
                    ScanFailed++;
                ScanDone++;
                ScanProgressChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _scan = null;
            ScanProgressChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Menghentikan pemeriksaan library setelah lagu yang sedang diperiksa selesai.</summary>
    public void StopScan() => _scan?.Cancel();
}
