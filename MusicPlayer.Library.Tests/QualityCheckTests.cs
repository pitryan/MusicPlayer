using Microsoft.Data.Sqlite;
using MusicPlayer.Services;

namespace MusicPlayer.Library.Tests;

public sealed class QualityCheckTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("AppMus-Quality-");
    private readonly LibraryDatabase _database;

    public QualityCheckTests()
    {
        _database = new LibraryDatabase(Path.Combine(_root.FullName, "library.db"));
        _database.AddFolder(_root.FullName);
    }

    public void Dispose()
    {
        TestDatabase.ClearPool(_database.DatabasePath);
        _root.Delete(recursive: true);
    }

    private Track Song(string name) => new()
    {
        FilePath = Path.Combine(_root.FullName, name), FolderPath = _root.FullName,
        Codec = "FLAC", BitsPerSample = 24, SampleRate = 96000, FileSize = 123, ModifiedUtcTicks = 456
    };

    private static QualityReport Report(SourceVerdict verdict = SourceVerdict.Genuine) =>
        new(96000, 32, false, 24, null, verdict, null, [new(0, -90), new(48000, -80)]);

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _database.DatabasePath }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task FullReport_OnlyLastChartStaysCached_StampAndRecheckInvalidateIt()
    {
        var a = Song("A.flac");
        var b = Song("B.flac");
        _database.UpsertTracks([a, b]);
        var verdict = SourceVerdict.Genuine;
        var service = new QualityCheckService(_database, _ => Report(verdict));
        var updates = new List<QualityReport>();
        service.Checked += (_, item) => updates.Add(item.Report);
        var first = await service.AnalyzeAsync(a);
        Assert.Same(first, service.Cached(a with { FilePath = a.FilePath.ToLowerInvariant() }));
        await service.AnalyzeAsync(b);
        var loaded = service.Cached(a);
        Assert.NotSame(first, loaded);
        Assert.Equal(2, loaded!.Spectrum.Count);
        Assert.Same(loaded, service.Cached(a));
        Assert.Null(service.Cached(a with { FileSize = 987 }));
        Assert.Null(service.Cached(a with { ModifiedUtcTicks = 789 }));
        verdict = SourceVerdict.Upsampled;
        var replacement = await service.AnalyzeAsync(a);
        Assert.Same(replacement, service.Cached(a));
        Assert.Equal(verdict, replacement.Verdict);
        Assert.Equal(3, updates.Count);
        Assert.All(updates, r => Assert.Empty(r.Spectrum));
        Assert.All(_database.GetQualityReports().Values, r => Assert.Empty(r.Spectrum));
    }

    [Fact]
    public async Task Cache_MissingDatabaseDoesNotHideThePreviousSelection_AndCanRetry()
    {
        var a = Song("a");
        var b = Song("b");
        var service = new QualityCheckService(_database, _ => Report());
        await service.AnalyzeAsync(b);
        var last = await service.AnalyzeAsync(a);
        Execute("ALTER TABLE quality_reports RENAME TO unavailable");
        Assert.Null(service.Cached(b));
        Assert.Same(last, service.Cached(a));
        Execute("ALTER TABLE unavailable RENAME TO quality_reports");
        Assert.Equal(2, service.Cached(b)!.Spectrum.Count);
    }

    [Fact]
    public async Task Scan_StopsAfterCurrentTrack_ResumesOnlyPendingLossless_AndSkipsDuplicateStart()
    {
        var tracks = new[]
        {
            Song("a"), Song("b") with { Codec = "m4a", BitrateKbps = 700 },
            Song("c") with { Codec = "M4A", BitrateKbps = 699 }, Song("d") with { Codec = "MP3" }
        };
        _database.UpsertTracks(tracks);
        var called = new List<string>();
        var service = new QualityCheckService(_database, path => { called.Add(path); return Report(); });
        Task? duplicate = null;
        void Stop(object? sender, (Track Track, QualityReport Report) item)
        {
            duplicate = service.ScanLibraryAsync();
            service.StopScan();
        }
        service.Checked += Stop;
        await service.ScanLibraryAsync();
        service.Checked -= Stop;
        Assert.True(duplicate?.IsCompletedSuccessfully);
        Assert.False(service.IsScanning);
        Assert.Equal((1, 2, 0), (service.ScanDone, service.ScanTotal, service.ScanFailed));
        Assert.Equal(tracks[1].FilePath, Assert.Single(service.TracksToCheck()).FilePath);
        await service.ScanLibraryAsync();
        Assert.Equal((1, 1), (service.ScanDone, service.ScanTotal));
        Assert.Equal([tracks[0].FilePath, tracks[1].FilePath], called);
        Assert.Empty(service.TracksToCheck());
        await service.ScanLibraryAsync();
        Assert.Equal((0, 0), (service.ScanDone, service.ScanTotal));
        Assert.Equal(2, called.Count);
    }

    [Fact]
    public async Task Scan_CancelDuringPreparation_DoesNotStartDecoderOrKeepBusy()
    {
        _database.UpsertTracks([Song("a")]);
        int count = 0;
        var service = new QualityCheckService(_database, _ => { count++; return Report(); });
        void Cancel(object? sender, EventArgs args)
        {
            if (service.IsScanning && service.ScanTotal == 0)
                service.StopScan();
        }
        service.ScanProgressChanged += Cancel;
        await service.ScanLibraryAsync();
        service.ScanProgressChanged -= Cancel;
        Assert.False(service.IsScanning);
        Assert.Equal(0, count);
        await service.ScanLibraryAsync();
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Scan_FileOrAnalyzerChange_MatchesValidityOfSavedSummaries()
    {
        var a = Song("a");
        var b = Song("b");
        var c = Song("c");
        _database.UpsertTracks([a, b, c]);
        var service = new QualityCheckService(_database, _ => Report());
        await service.ScanLibraryAsync();
        _database.UpsertTracks([a with { FileSize = 999 }, b with { ModifiedUtcTicks = 888 }]);
        Assert.Equal([a.FilePath, b.FilePath], service.TracksToCheck().Select(t => t.FilePath));
        Assert.Equal(c.FilePath, Assert.Single(_database.GetQualityReports()).Key);
        Execute("UPDATE quality_reports SET analyzer_version = -1");
        Assert.Equal(3, service.TracksToCheck().Count);
        Assert.Empty(_database.GetQualityReports());
        await service.ScanLibraryAsync();
        Assert.Equal(3, _database.GetQualityReports().Count);
    }

    [Fact]
    public async Task Scan_UnreadableSong_DoesNotBlockOtherSongs_AndCanBeRetried()
    {
        var a = Song("a");
        _database.UpsertTracks([a, Song("b")]);
        bool fail = true;
        var service = new QualityCheckService(_database, path =>
            fail && path == a.FilePath ? throw new IOException("unreadable") : Report());
        await service.ScanLibraryAsync();
        Assert.Equal((2, 2, 1), (service.ScanDone, service.ScanTotal, service.ScanFailed));
        Assert.Equal(a.FilePath, Assert.Single(service.TracksToCheck()).FilePath);
        await Assert.ThrowsAsync<IOException>(() => service.AnalyzeAsync(a));
        fail = false;
        await service.ScanLibraryAsync();
        Assert.Equal((1, 1, 0), (service.ScanDone, service.ScanTotal, service.ScanFailed));
        Assert.Empty(service.TracksToCheck());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Scan_DatabaseFailureAlwaysReleasesBusyState_AndAllowsRetry(bool failBeforeLoop)
    {
        _database.UpsertTracks([Song("a")]);
        var service = new QualityCheckService(_database, _ => Report());
        var states = new List<bool>();
        service.ScanProgressChanged += (_, _) => states.Add(service.IsScanning);
        Execute(failBeforeLoop ? "ALTER TABLE quality_reports RENAME TO unavailable" :
            "CREATE TRIGGER fail BEFORE INSERT ON quality_reports BEGIN SELECT RAISE(ABORT, 'no write'); END");
        await Assert.ThrowsAsync<SqliteException>(service.ScanLibraryAsync);
        Assert.False(service.IsScanning);
        Assert.True(states.First());
        Assert.False(states.Last());
        Assert.Equal((0, 0), (service.ScanDone, service.ScanFailed));
        Execute(failBeforeLoop ? "ALTER TABLE unavailable RENAME TO quality_reports" : "DROP TRIGGER fail");
        await service.ScanLibraryAsync();
        Assert.Equal(1, service.ScanDone);
        Assert.False(service.IsScanning);
        Assert.Empty(service.TracksToCheck());
    }

    [Fact]
    public void Results_RecheckCountsOnce_ExcludesExternalStaleAndLossyTracksFromTotals()
    {
        var a = Song("a");
        var b = Song("b") with { BitsPerSample = 16 };
        var c = Song("c") with { Codec = "MP3" };
        var padded = Report(SourceVerdict.Upsampled) with { EffectiveBits = 16 };
        var results = new QualityResults([a, b, c], new Dictionary<string, QualityReport>
        {
            [a.FilePath] = padded, [c.FilePath] = padded
        });
        (int, int, int, int, int) Counts() =>
            (results.CheckedCount, results.Pending, results.Upsampled, results.Lossy, results.Padded);
        Assert.Equal((1, 1, 1, 0, 1), Counts());
        Assert.False(results.Update(Song("outside"), padded));
        Assert.False(results.Update(a with { ModifiedUtcTicks = 789 }, Report()));
        Assert.False(results.Update(b with { FileSize = 111 }, Report()));
        Assert.Equal((1, 1, 1, 0, 1), Counts());
        Assert.True(results.Update(b, padded));
        Assert.True(results.Update(b, padded));
        Assert.Equal((2, 0, 2, 0, 1), Counts());
        Assert.True(results.Update(a, padded with { IsFloat = true, Verdict = SourceVerdict.LikelyLossy }));
        Assert.True(results.Update(b, Report(SourceVerdict.LimitedBandwidth)));
        Assert.Equal((2, 0, 0, 2, 0), Counts());
        Assert.Equal([a, b, c], results.CheckedSongs.Select(r => r.Track));
        Assert.All(results.CheckedSongs, r => Assert.Empty(r.Report.Spectrum));
    }
}
