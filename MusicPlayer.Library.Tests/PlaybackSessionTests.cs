namespace MusicPlayer.Library.Tests;

/// <summary>File sesi (PlaybackSessionFile) dan pencarian lagu-lagunya di database saat sesi dipulihkan.</summary>
public sealed class PlaybackSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MusicPlayer.Tests", Guid.NewGuid().ToString("N"));
    private string SessionPath => Path.Combine(_root, "session.json");

    public PlaybackSessionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        // Lihat LibraryScannerTests.Dispose
        TestDatabase.ClearPool(Path.Combine(_root, "library.db"));
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void SaveThenLoad_GivesTheSameSession()
    {
        var session = new PlaybackSession(
            @"D:\music\Japan\心做し.flac",
            TimeSpan.FromMilliseconds(123_456),
            [@"D:\music\a.flac", @"D:\music\b.flac"],
            [new SessionEntry(@"D:\music\c.flac", false, 1), new SessionEntry(@"D:\music\d.flac", true, -1)]);

        PlaybackSessionFile.Save(SessionPath, session);
        var loaded = PlaybackSessionFile.Load(SessionPath)!;

        Assert.Equal(session.Current, loaded.Current);
        Assert.Equal(session.Position, loaded.Position);
        Assert.Equal(session.Previous, loaded.Previous);
        Assert.Equal(session.UpNext, loaded.UpNext);
        Assert.Empty(loaded.ExternalPaths);
        Assert.DoesNotContain("\"external\"", File.ReadAllText(SessionPath));
        Assert.False(File.Exists(SessionPath + ".tmp"));
    }

    [Fact]
    public void Load_ReadsLegacySessionWithoutAssumingMissingFilesAreExternal()
    {
        File.WriteAllText(SessionPath, """
            {"version":1,"current":"old.flac","positionMs":42000,"previous":[],"upNext":[]}
            """);
        var session = PlaybackSessionFile.Load(SessionPath)!;
        Assert.Equal(TimeSpan.FromSeconds(42), session.Position);
        Assert.Empty(session.ExternalPaths);
    }

    [Fact]
    public void Load_IgnoresInvalidExternalMarkersWithoutLosingTheQueue()
    {
        File.WriteAllText(SessionPath, """
            {"version":1,"current":"old.flac","positionMs":0,"previous":[],
             "upNext":[{"path":"next.wav","autoplay":false,"original":-1}],
             "external":[null,123,"next.wav"]}
            """);
        var session = PlaybackSessionFile.Load(SessionPath)!;
        Assert.Equal("next.wav", Assert.Single(session.ExternalPaths));
        Assert.Equal("next.wav", Assert.Single(session.UpNext).Path);
    }

    [Fact]
    public void DamagedCurrentAndRows_RestoreTheFirstValidSongFromZeroWithDuplicates()
    {
        var db = new LibraryDatabase(Path.Combine(_root, "library.db"));
        db.AddFolder(_root);
        var track = new Track { FilePath = Path.Combine(_root, "song.flac"), FolderPath = _root };
        db.UpsertTracks([track]);
        string file = System.Text.Json.JsonSerializer.Serialize(track.FilePath);
        File.WriteAllText(SessionPath, $$"""
            {"version":1,"current":null,"positionMs":5500,
             "previous":[null,42,"","\u0000","   ",{{file}},"\uD800"],
             "upNext":[null,42,{},{"path":null,"autoplay":false,"original":-1},
                       {"path":"  ","autoplay":true,"original":1},
                       {"path":"bad","autoplay":"yes","original":1},
                       {"path":"bad","autoplay":false,"original":4294967296},
                       {"path":{{file}},"autoplay":false,"original":3},
                       {"path":{{file}},"autoplay":true,"original":-1}],
             "external":[null,"","bad\u0000path","  ",13,"external.wav"]}
            """);

        var saved = PlaybackSessionFile.Load(SessionPath)!;
        Assert.Equal(track.FilePath, saved.Current);
        Assert.Equal(TimeSpan.Zero, saved.Position);
        Assert.Equal([track.FilePath], saved.Previous);
        Assert.Equal(new SessionEntry(track.FilePath, true, -1), Assert.Single(saved.UpNext));
        Assert.Equal(["external.wav"], saved.ExternalPaths);
        Assert.Equal(track.FilePath, Assert.Single(AudioFiles.ResolveSession(db, saved)).Value.FilePath);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("123")]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    [InlineData("\"\\u0000\"")]
    public void InvalidCurrentWithoutAnotherSong_StartsWithoutASession(string current)
    {
        File.WriteAllText(SessionPath, $$"""
            {"version":1,"current":{{current}},"positionMs":0,"previous":["previous.flac"],"upNext":[]}
            """);
        Assert.Null(PlaybackSessionFile.Load(SessionPath));
    }

    [Theory]
    [InlineData("9223372036854775807")]
    [InlineData("922337203685478")]
    [InlineData("-1")]
    [InlineData("1e99")]
    [InlineData("null")]
    [InlineData("\"oops\"")]
    public void BadPosition_KeepsTheSongAndResetsTime(string milliseconds)
    {
        File.WriteAllText(SessionPath, $$"""
            {"version":1,"current":"valid.flac","positionMs":{{milliseconds}},"previous":null,"upNext":[]}
            """);

        var saved = PlaybackSessionFile.Load(SessionPath)!;
        Assert.Equal("valid.flac", saved.Current);
        Assert.Equal(TimeSpan.Zero, saved.Position);
    }

    [Fact]
    public void LargestWholeMillisecond_RoundTripsWithoutOverflowOrRoundingUp()
    {
        var last = TimeSpan.FromTicks(TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond);
        PlaybackSessionFile.Save(SessionPath, new PlaybackSession("song.flac", TimeSpan.MaxValue, [], []));
        Assert.Equal(last, PlaybackSessionFile.Load(SessionPath)!.Position);
    }

    [Fact]
    public void InterruptedSave_DoesNotReplaceTheLastCompleteSessionAndCanRetry()
    {
        var session = new PlaybackSession("song.flac", TimeSpan.FromSeconds(25), [], []);
        PlaybackSessionFile.Save(SessionPath, session);
        var updated = session with { Position = TimeSpan.FromMinutes(2) };
        string temp = SessionPath + ".tmp";
        File.WriteAllText(temp, """{"version":1,"current":""");
        using (File.Open(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            PlaybackSessionFile.Save(SessionPath, updated);
            Assert.Equal(session.Position, PlaybackSessionFile.Load(SessionPath)!.Position);
        }
        Assert.Equal(session.Position, PlaybackSessionFile.Load(SessionPath)!.Position);
        PlaybackSessionFile.Save(SessionPath, updated);
        Assert.Equal(updated.Position, PlaybackSessionFile.Load(SessionPath)!.Position);
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void SavingNoSession_RemovesTheSavedOne()
    {
        PlaybackSessionFile.Save(SessionPath, new PlaybackSession(@"D:\music\a.flac", TimeSpan.Zero, [], []));

        PlaybackSessionFile.Save(SessionPath, null);

        Assert.False(File.Exists(SessionPath));
        Assert.Null(PlaybackSessionFile.Load(SessionPath));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":2,\"current\":\"a\",\"positionMs\":0,\"previous\":[],\"upNext\":[]}")]
    public void DamagedOrNewerFile_IsIgnored(string content)
    {
        File.WriteAllText(SessionPath, content);

        Assert.Null(PlaybackSessionFile.Load(SessionPath));
    }

    [Fact]
    public void GetTracksByPath_FindsSongsStillInTheLibrary_IgnoringCase()
    {
        var database = new LibraryDatabase(Path.Combine(_root, "library.db"));
        string folder = Path.Combine(_root, "Music");
        Directory.CreateDirectory(folder);
        database.AddFolder(folder);

        // Lebih dari satu kelompok query (500 path per query)
        var tracks = Enumerable.Range(0, 1200)
            .Select(i => new Track { FilePath = Path.Combine(folder, $"song{i}.flac"), FolderPath = folder, Title = $"Song {i}" })
            .ToList();
        database.UpsertTracks(tracks);

        var wanted = tracks.Select(t => t.FilePath.ToUpperInvariant()).Append(Path.Combine(folder, "deleted.flac"));
        var found = database.GetTracksByPath(wanted);

        Assert.Equal(1200, found.Count);
        Assert.Equal("Song 1199", found[tracks[1199].FilePath].Title);
        Assert.False(found.ContainsKey(Path.Combine(folder, "deleted.flac")));
    }
}
