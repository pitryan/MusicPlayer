using Microsoft.Data.Sqlite;

namespace MusicPlayer.Library.Tests;

/// <summary>
/// File yang dibuka dari luar aplikasi (Open with, drag & drop): file dan folder menjadi daftar lagu, memakai data
/// library kalau lagunya ada di sana. Memakai fixture first.flac dan second.flac seperti LibraryScannerTests.
/// </summary>
public sealed class AudioFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MusicPlayer.Tests", Guid.NewGuid().ToString("N"));

    public AudioFilesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        // Lihat LibraryScannerTests.Dispose
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Expand_TakesAudioFilesFromFilesAndFolders_SortedByPath_EachOnce()
    {
        string album = Path.Combine(_root, "Album");
        string second = Copy("second.flac", Path.Combine("Album", "02 second.flac"));
        string first = Copy("first.flac", Path.Combine("Album", "01 first.flac"));
        string inSubfolder = Copy("first.flac", Path.Combine("Album", "Disc 2", "01 again.flac"));
        File.WriteAllText(Path.Combine(album, "cover.jpg"), "not audio");
        File.WriteAllText(Path.Combine(album, "._01 first.flac"), "macOS junk");
        string loose = Copy("second.flac", "loose.flac");

        // Urutan drop acak, folder dan file-nya sendiri sama-sama di-drop, ditambah path yang sudah tidak ada
        var files = AudioFiles.Expand([loose, album, second, Path.Combine(_root, "gone.flac"), Path.Combine(album, "cover.jpg")]);

        Assert.Equal([first, second, inSubfolder, loose], files);
    }

    [Fact]
    public void ToTracks_UsesTheLibrarySong_OrReadsTheTagsOfOtherFiles()
    {
        string inLibrary = Copy("first.flac", Path.Combine("Library", "first.flac"));
        string outside = Copy("second.flac", Path.Combine("Downloads", "second.flac"));
        var database = new LibraryDatabase(Path.Combine(_root, "library.db"));
        database.AddFolder(Path.GetDirectoryName(inLibrary)!);
        new LibraryScanner(database).Scan();
        long libraryId = Assert.Single(database.GetTracks()).Id;

        var tracks = AudioFiles.ToTracks(database, [outside, inLibrary, Path.Combine(_root, "gone.flac")]);

        Assert.Equal([outside, inLibrary], tracks.Select(t => t.FilePath));
        Assert.Equal("Second Title", tracks[0].Title); // dari tag, karena tidak ada di library
        Assert.Equal(0, tracks[0].Id);
        Assert.Equal(libraryId, tracks[1].Id);
        Assert.Single(database.GetTracks()); // file di luar library tidak ditambahkan
    }

    [Fact]
    public void Session_RoundTripsExternalTracksInPreviousCurrentAndPlayingNext()
    {
        string folder = Path.Combine(_root, "Downloads");
        string first = Copy("first.flac", Path.Combine("Downloads", "01.flac"));
        string current = Copy("second.flac", Path.Combine("Downloads", "02.flac"));
        string last = Copy("first.flac", Path.Combine("Downloads", "03.flac"));
        var db = new LibraryDatabase(Path.Combine(_root, "library.db"));
        var tracks = AudioFiles.ToTracks(db, AudioFiles.Expand([folder]));
        var queue = NewQueue();
        queue.Start(tracks, 1);
        queue.MoveTo(tracks[1], keepHistory: false);
        queue.Add(tracks[1]);
        string path = Path.Combine(_root, "session.json");
        PlaybackSessionFile.Save(path, queue.Snapshot(TimeSpan.FromSeconds(12)));

        var saved = PlaybackSessionFile.Load(path)!;
        Assert.Equal([first, current, last], saved.ExternalPaths);
        var found = AudioFiles.ResolveSession(db, saved);
        var restored = NewQueue();
        Assert.True(restored.Restore(saved, p => found.GetValueOrDefault(p)));
        Assert.Equal(first, Assert.Single(restored.Previous).FilePath);
        Assert.Equal("Second Title", restored.Current!.Title);
        Assert.Equal([last, current], restored.UpNext.Select(e => e.Track.FilePath));
        Assert.Equal(saved.ExternalPaths, restored.Snapshot(saved.Position)!.ExternalPaths);
        Assert.Empty(db.GetFolders());
        Assert.Equal(0, db.CountTracks());
    }

    [Fact]
    public void Session_NewLibraryEntryTakesPrecedenceOverExternalMarker()
    {
        string file = Copy("first.flac", "imported.flac");
        var db = new LibraryDatabase(Path.Combine(_root, "library.db"));
        var queue = NewQueue();
        queue.MoveTo(Assert.Single(AudioFiles.ToTracks(db, [file])), keepHistory: false);
        var session = queue.Snapshot(TimeSpan.Zero)!;
        Assert.Equal(file, Assert.Single(session.ExternalPaths));

        db.AddFolder(_root);
        new LibraryScanner(db).Scan();
        var found = AudioFiles.ResolveSession(db, session);
        Assert.True(found[file].Id > 0);
        Assert.True(queue.Restore(session, p => found.GetValueOrDefault(p)));
        Assert.Empty(queue.Snapshot(TimeSpan.Zero)!.ExternalPaths);
    }

    [Fact]
    public void Session_OnlyReadsSupportedReferencedFilesWithAnExternalMarker()
    {
        var db = new LibraryDatabase(Path.Combine(_root, "library.db"));
        string removed = Copy("first.flac", "removed.flac");
        string extra = Copy("second.flac", "unrelated.flac");
        string text = Copy("first.flac", "notes.txt");
        string good = Copy("second.flac", "good.flac");
        string missing = Path.Combine(_root, "missing.flac");
        string folder = Directory.CreateDirectory(Path.Combine(_root, "folder.flac")).FullName;
        var saved = new PlaybackSession(removed, TimeSpan.FromSeconds(29), [],
            [new(text, false, -1), new(missing, false, -1), new(folder, false, -1), new(good, false, -1)]);
        Assert.Empty(AudioFiles.ResolveSession(db, saved));

        var marked = saved with { ExternalPaths = [extra, text, missing, folder, good.ToUpperInvariant()] };
        var found = AudioFiles.ResolveSession(db, marked);
        Assert.Equal(good, Assert.Single(found).Value.FilePath);
        var queue = NewQueue();
        Assert.True(queue.Restore(marked, p => found.GetValueOrDefault(p)));
        Assert.Equal(good, queue.Current!.FilePath);
        Assert.Empty(queue.UpNext);
    }

    [Fact]
    public void Session_RestoresManyExternalTagsInQueueOrderAndReusesDuplicates()
    {
        var db = new LibraryDatabase(Path.Combine(_root, "library.db"));
        string[] files = Enumerable.Range(0, 32)
            .Select(i => Copy(i % 2 == 0 ? "first.flac" : "second.flac", $"{i}.flac")).ToArray();
        var next = files.Reverse().Append(files[1]).Select(p => new SessionEntry(p, false, -1)).ToArray();
        var saved = new PlaybackSession(files[1], TimeSpan.Zero, [files[0]], next) { ExternalPaths = files };

        var found = AudioFiles.ResolveSession(db, saved);
        Assert.Equal(files.Length, found.Count);
        var queue = NewQueue();
        Assert.True(queue.Restore(saved, p => found.GetValueOrDefault(p)));
        Assert.Same(queue.Current, queue.UpNext[^1].Track);
        Assert.Same(queue.Previous[0], queue.UpNext[^2].Track);
        Assert.Equal(next, queue.Snapshot(TimeSpan.Zero)!.UpNext);
        for (int i = 0; i < files.Length; i++)
            Assert.Equal(i % 2 == 0 ? "First Title" : "Second Title", found[files[i]].Title);
        Assert.Equal(0, db.CountTracks());
    }

    [Fact]
    public void ExternalOpen_StopsExpandingAndReadingTagsAfterAnotherSelection()
    {
        string file = Copy("first.flac", "track.flac");
        var db = new LibraryDatabase(Path.Combine(_root, "library.db"));
        using var selection = new CancellationTokenSource();
        IEnumerable<string> Paths()
        {
            yield return file;
            selection.Cancel();
            yield return _root;
        }

        Assert.Throws<OperationCanceledException>(() => AudioFiles.Expand(Paths(), selection.Token));
        Assert.Throws<OperationCanceledException>(() => AudioFiles.ToTracks(db, [file], selection.Token));
        Assert.Equal(0, db.CountTracks());
    }

    [Fact]
    public void Session_AbortsWhenReplacedByNewFileActivation()
    {
        var db = new LibraryDatabase(Path.Combine(_root, "library.db"));
        string file = Copy("first.flac", "song.flac");
        var saved = new PlaybackSession(file, TimeSpan.Zero, [], []) { ExternalPaths = [file] };
        var token = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => AudioFiles.ResolveSession(db, saved, token));
    }

    private static TrackQueue<Entry> NewQueue() => new([], (track, autoplay) => new Entry(track, autoplay));

    private sealed class Entry(Track track, bool autoplay) : IQueueEntry
    {
        public Track Track { get; private set; } = track;
        public bool IsAutoplay => autoplay;
        public void UpdateTrack(Track track) => Track = track;
    }

    [Theory]
    [InlineData("song.FLAC", true)]
    [InlineData("夜.part2.Mp3", true)]
    [InlineData("song.WaV", true)]
    [InlineData("song.AAC", true)]
    [InlineData("song.m4a", true)]
    [InlineData("song.ogg", false)]
    [InlineData("song.flac.lrc", false)]
    [InlineData("song", false)]
    [InlineData("._song.flac", false)]
    [InlineData("cover.jpg", false)]
    public void IsAudioFile_KnowsTheSupportedFormats(string name, bool expected) =>
        Assert.Equal(expected, AudioFiles.IsAudioFile(Path.Combine(_root, name)));

    [Fact]
    public void MayAffectLibrary_AudioFilesAndFolders_ButNotOtherFiles()
    {
        // Nama folder bertitik, seperti album "SEKAI ALBUM vol.3": tetap dikenali sebagai folder
        string album = Path.Combine(_root, "SEKAI ALBUM vol.3");
        Directory.CreateDirectory(album);
        string song = Path.Combine(album, "01 song.flac");
        string cover = Path.Combine(album, "cover.jpg");
        string lyrics = Path.Combine(album, "01 song.lrc");

        Assert.True(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Created, song));
        Assert.True(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Created, album)); // folder yang dipindah ke sini
        Assert.False(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Created, cover));

        Assert.True(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Changed, song)); // tag diubah aplikasi lain
        Assert.False(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Changed, lyrics)); // disimpan editor lirik
        Assert.False(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Changed, album));

        Assert.True(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Deleted, cover)); // bisa saja itu folder

        Assert.True(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Renamed, album, Path.Combine(_root, "old vol.2")));
        Assert.True(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Renamed, song, Path.Combine(album, "download.tmp")));
        Assert.True(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Renamed, Path.Combine(album, "x.tmp"), song));
        Assert.False(AudioFiles.MayAffectLibrary(WatcherChangeTypes.Renamed, cover, Path.Combine(album, "folder.jpg")));
    }

    private string Copy(string fixture, string relativePath)
    {
        string path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Scanner", fixture), path);
        return path;
    }
}
