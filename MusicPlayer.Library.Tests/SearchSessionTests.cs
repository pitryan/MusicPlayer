using MusicPlayer.Services;

namespace MusicPlayer.Library.Tests;

public sealed class SearchSessionTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("AppMus-Search-");
    private readonly LibraryDatabase _db;

    public SearchSessionTests()
    {
        _db = new LibraryDatabase(Path.Combine(_folder.FullName, "db.sqlite"));
        _db.AddFolder(_folder.FullName);
    }

    public void Dispose()
    {
        TestDatabase.ClearPool(_db.DatabasePath);
        _folder.Delete(recursive: true);
    }

    private Track Song(int number, string artist, string album, string title) => new()
    {
        FilePath = Path.Combine(_folder.FullName, $"{number}.flac"), FolderPath = _folder.FullName,
        Artist = artist, Album = album, Title = title, Duration = TimeSpan.FromMinutes(3)
    };

    [Fact]
    public void RefinementUpdatesTheSameHistoryEntryAndDropsOldResultsAndPosition()
    {
        _db.UpsertTracks([Song(1, "Harbor", "West", "A"), Song(2, "Harbor 夜", "East", "B")]);
        var session = new SearchSession("Har");
        var original = session.Results(_db, 1);
        Assert.Equal(2, original.Songs.Count);
        session.Position = new(500, null, new SearchTarget.Album("Harbor", "West"), 20);
        Assert.True(session.ChangeQuery("  Harbor 夜  "));
        Assert.Equal("Harbor 夜", session.Query);
        Assert.Null(session.Position);
        Assert.Null(session.LibraryVersion);
        var narrowed = session.Results(_db, 1);
        Assert.Equal("East", Assert.Single(narrowed.Albums).Title);
        Assert.Equal("Harbor 夜", Assert.Single(narrowed.Artists).Name);
        Assert.Equal("B", Assert.Single(narrowed.Songs).Title);

        var position = new SearchPosition(52, null, new SearchTarget.Artist("Harbor 夜"), 10);
        session.Position = position;
        Assert.False(session.ChangeQuery("Harbor 夜 "));
        Assert.Same(narrowed, session.Results(_db, 1));
        Assert.Same(position, session.Position);
    }

    [Fact]
    public void UpdatingTheLibraryRefreshesDataAndKeepsTheOriginalBookmarkForBack()
    {
        var first = Song(1, "North", "Same", "North track");
        var second = Song(2, "South", "Same", "South track");
        _db.UpsertTracks([first, second]);
        var session = new SearchSession("Same");
        var results = session.Results(_db, 1);
        var position = new SearchPosition(100, second.FilePath, new SearchTarget.Album("South", "Same"), 20);
        session.Position = position;
        Assert.Equal(2, results.Albums.Count);
        _db.UpsertTracks([first with { Album = "Elsewhere" }, second with { Title = "New title" }]);
        var refreshed = session.Results(_db, 2);
        Assert.NotSame(results, refreshed);
        Assert.Equal(2, session.LibraryVersion);
        Assert.Equal("South", Assert.Single(refreshed.Albums).Artist);
        Assert.Equal("New title", Assert.Single(refreshed.Songs).Title);
        Assert.Same(position, session.Position);
        Assert.Same(refreshed, session.Results(_db, 2));
        Assert.Empty(_db.GetRecentPlays());
    }

    [Fact]
    public void ClearingAndRestartingDoNotLeakAnotherSearchOrMatchEverySong()
    {
        _db.UpsertTracks([Song(1, "Artist", "Record", "First")]);
        var session = new SearchSession("First");
        var song = Assert.Single(session.Results(_db, 0).Songs);
        session.Position = new(50, song.FilePath, new SearchTarget.Song(song.FilePath), 12);
        Assert.True(session.ChangeQuery("   "));
        Assert.Equal("", session.Query);
        Assert.Null(session.Position);
        Assert.Empty(session.Results(_db, 0).Songs);
        Assert.Empty(session.Results(_db, 0).Albums);
        Assert.Empty(session.Results(_db, 0).Artists);
        var fresh = new SearchSession("First");
        Assert.Null(fresh.Position);
        Assert.Single(fresh.Results(_db, 0).Songs);
        Assert.Empty(session.Results(_db, 0).Songs);
    }

    [Fact]
    public void NoHitsCanBecomeResultsAfterScanWithoutAnotherKeystroke()
    {
        var session = new SearchSession("100%_live");
        _db.UpsertTracks([Song(1, "Artist", "Record", "100AAlive")]);
        Assert.Empty(session.Results(_db, 2).Songs);
        _db.UpsertTracks([Song(2, "Artist", "Record", "100%_live")]);
        Assert.Equal("100%_live", Assert.Single(session.Results(_db, 3).Songs).Title);
    }

    [Fact]
    public void HistoryOnlyHoldsTheDisplayedSubsetAndPreservesLibraryOrdering()
    {
        _db.UpsertTracks(Enumerable.Range(0, 120)
            .Select(i => Song(i, $"Band {i / 5:D2}", $"Record {i / 5:D2}", $"Track {i:D3}")).ToArray());
        var session = new SearchSession("band");
        var results = session.Results(_db, 0);
        Assert.Equal(12, results.Artists.Count);
        Assert.Equal(12, results.Albums.Count);
        Assert.Equal(50, results.Songs.Count);
        Assert.Equal(_db.GetArtists().Take(12), results.Artists);
        Assert.Equal(_db.GetAlbums().Take(12), results.Albums);
        Assert.Equal(_db.Search("band", 50), results.Songs);
    }
}
