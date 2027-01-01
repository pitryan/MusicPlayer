using MusicPlayer.Services;

namespace MusicPlayer.Library.Tests;

public sealed partial class PlaylistMembershipTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MusicPlayer.Tests", Guid.NewGuid().ToString("N"));
    private readonly LibraryDatabase _db;
    private readonly Track _song;
    private readonly Track _outside;
    private readonly PlaylistsService _playlists;
    private readonly FavouritesService _favourites;

    public PlaylistMembershipTests()
    {
        _db = new LibraryDatabase(Path.Combine(_root, "library.db"));
        _playlists = new PlaylistsService(_db);
        _favourites = new FavouritesService(_db);
        string Copy(string folder)
        {
            string target = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, folder)).FullName, "song.flac");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Scanner", "first.flac"), target);
            return target;
        }

        string inside = Copy("Music");
        string outside = Copy("Music2");
        _db.AddFolder(Path.GetDirectoryName(inside)!);
        new LibraryScanner(_db).Scan();
        var tracks = AudioFiles.ToTracks(_db, [inside, outside]);
        _song = tracks[0];
        _outside = tracks[1];
    }

    public void Dispose()
    {
        TestDatabase.ClearPool(_db.DatabasePath);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void FolderFavourites_FollowScannedFilesWithoutForgettingMissingSongs()
    {
        Assert.True(_favourites.Set(_song, true));
        Assert.Equal([_song.FilePath], _db.GetFavouritePaths(availableOnly: true));
        var moved = Path.Combine(_root, "temporarily-outside.flac");
        File.Move(_song.FilePath, moved);
        new LibraryScanner(_db).Scan();
        Assert.Empty(_db.GetFavouritePaths(availableOnly: true));
        Assert.Equal([_song.FilePath], _db.GetFavouritePaths());

        File.Move(moved, _song.FilePath);
        new LibraryScanner(_db).Scan();
        Assert.Equal([_song.FilePath], _db.GetFavouritePaths(availableOnly: true));
    }

    [Fact]
    public void MixedSelection_LeavesNoHiddenPathsEmptyPlaylistOrFavouriteEvent()
    {
        long existing = _playlists.CreateWith("Existing", [_song])!.Value;
        int changes = 0;
        _playlists.Changed += (_, _) => changes++;
        _favourites.Changed += (_, _) => changes++;

        Assert.Null(_playlists.CreateWith("New", [_song, _outside]));
        Assert.Null(_playlists.Add(existing, [_song, _outside, _song], skipExisting: false));
        Assert.False(_favourites.Set(_outside, true));
        Assert.False(_favourites.IsFavourite(_outside));
        Assert.Empty(_db.GetFavouritePaths());
        Assert.Empty(_db.GetFavouriteTracks());
        Assert.Equal(existing, Assert.Single(_playlists.GetAll()).Id);
        Assert.Equal([_song.FilePath], _db.GetPlaylistPaths(existing));
        Assert.Equal(_song, Assert.Single(_playlists.GetEntries(existing)).Track);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Preflight_CountsOccurrencesAcrossChunksAndExportKeepsTheWholeSelection()
    {
        var selection = Enumerable.Repeat(_song.FilePath.ToUpperInvariant(), 500)
            .Prepend(_outside.FilePath).Append(_outside.FilePath);
        Assert.Equal([_outside.FilePath, _outside.FilePath], _db.MissingTrackPaths(selection));
        var export = M3uPlaylist.Export([_outside, _song, _outside], "Selection", _root);
        var paths = export.Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith('#'));
        Assert.Equal(["Music2/song.flac", "Music/song.flac", "Music2/song.flac"], paths);
        Assert.Single(_db.GetFolders());
        Assert.Equal(1, _db.CountTracks());
        Assert.Empty(_playlists.GetAll());
        Assert.Empty(_db.GetFavouritePaths());
    }

    [Fact]
    public void AfterExplicitImport_OriginalSelectionCanBeSavedIncludingDuplicates()
    {
        Track[] selection = [_outside, _song, _outside];
        _db.AddFolder(_outside.FolderPath);
        Assert.Equal(2, _db.MissingTrackPaths(selection.Select(t => t.FilePath)).Count);
        new LibraryScanner(_db).Scan();
        Assert.Empty(_db.MissingTrackPaths(selection.Select(t => t.FilePath)));

        int changes = 0;
        _playlists.Changed += (_, _) => changes++;
        _favourites.Changed += (_, _) => changes++;
        long id = _playlists.CreateWith("New", selection)!.Value;
        Assert.Equal(0, _playlists.Add(id, selection, skipExisting: true));
        Assert.Equal(1, _playlists.Add(id, [_outside], skipExisting: false));
        Assert.Equal([_outside.FilePath, _song.FilePath, _outside.FilePath, _outside.FilePath],
            _playlists.GetEntries(id).Select(e => e.Track.FilePath));
        Assert.True(_favourites.Set(_outside, true));
        Assert.True(_favourites.IsFavourite(_outside));
        Assert.Equal(_outside.FilePath, Assert.Single(_db.GetFavouriteTracks()).FilePath);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void FolderRemovedWhileChoosing_RejectsNewWritesAndKeepsExistingLinksRecoverable()
    {
        long existing = _playlists.CreateWith("Existing", [_song])!.Value;
        Assert.True(_favourites.Set(_song, true));
        Assert.Empty(_db.MissingTrackPaths([_song.FilePath]));
        _db.RemoveFolder(_song.FolderPath);
        Assert.Null(_playlists.Add(existing, [_song], skipExisting: false));
        Assert.Null(_playlists.CreateWith("New", [_song]));
        Assert.Equal([_song.FilePath], _db.GetPlaylistPaths(existing));
        Assert.True(_favourites.Set(_song, false));
        Assert.False(_favourites.Set(_song, true));
        _db.AddFolder(_song.FolderPath);
        new LibraryScanner(_db).Scan();
        Assert.Single(_playlists.GetEntries(existing));
        Assert.Empty(_db.GetFavouritePaths());
    }

    [Fact]
    public void PlaylistDeletedDuringScan_DoesNotLeaveItemsForTheNextPlaylist()
    {
        long id = _playlists.Create("Old");
        _playlists.Delete(id);
        Assert.Null(_playlists.Add(id, [_song], skipExisting: false));
        Assert.Empty(_db.GetPlaylistPaths(id));
        long smart = _playlists.CreateSmart("Smart", new SmartPlaylistRules(true, []));
        Assert.Null(_playlists.Add(smart, [_song], skipExisting: false));
        Assert.Empty(_db.GetPlaylistPaths(smart));
    }

    [Fact]
    public void OfflineDriveAndRereadTags_AreStillLibrarySongs()
    {
        var raw = TagReader.Read(_song.FilePath, FileStamp.From(new FileInfo(_song.FilePath)), out _);
        Assert.Equal(0, raw.Id);
        Directory.Move(_song.FolderPath, Path.Combine(_root, "Away"));
        new LibraryScanner(_db).Scan();
        Assert.Empty(_db.MissingTrackPaths([raw.FilePath]));
        Assert.True(_favourites.Set(raw, true));
        long id = _playlists.CreateWith("Offline", [raw])!.Value;
        Assert.Single(_playlists.GetEntries(id));
        Assert.Single(_db.GetFavouriteTracks());
    }
}
