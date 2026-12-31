namespace MusicPlayer.Library.Tests;

public sealed partial class PlaylistMembershipTests
{
    private sealed class QueueRow(Track track, bool autoplay = false) : IQueueEntry
    {
        public Track Track { get; private set; } = track;
        public bool IsAutoplay => autoplay;
        public void UpdateTrack(Track updated) => Track = updated;
    }

    [Fact]
    public async Task SaveQueue_CapturesRowsBeforeAwaitAndLeavesPlaybackAndUndoAlone()
    {
        _db.AddFolder(_outside.FolderPath);
        new LibraryScanner(_db).Scan();
        var rows = new System.Collections.ObjectModel.ObservableCollection<QueueRow>();
        var queue = new TrackQueue<QueueRow>(rows, (track, auto) => new(track, auto), new Random(6));
        queue.Start([_song, _outside, _song, _outside, _song, _outside], 1);
        queue.MoveTo(_outside, false);
        queue.SetShuffle(true);
        rows.Move(0, 1);
        queue.Remove(rows[1]);
        var before = queue.Snapshot(TimeSpan.FromSeconds(5))!;
        var preview = await _playlists.PreviewQueueAsync(rows);
        Assert.Same(preview.All, preview.Manual);
        Assert.Equal(0, preview.AutoplayCount);
        var saved = await _playlists.SaveQueueAsync("  Night drive  ", preview.Manual, false);
        Assert.NotNull(saved);
        Assert.Equal("Night drive", _playlists.Find(saved.Value)!.Name);
        Assert.Equal(before.UpNext.Select(e => e.Path), _playlists.GetEntries(saved.Value).Select(e => e.Track.FilePath));
        var after = queue.Snapshot(before.Position)!;
        Assert.Equal(before.Current, after.Current);
        Assert.Equal(before.Previous, after.Previous);
        Assert.Equal(before.UpNext, after.UpNext);
        Assert.True(queue.IsShuffle);
        Assert.True(queue.Undo());
        Assert.Equal(4, rows.Count);
        Assert.Empty(_db.GetRecentPlays());
    }

    [Fact]
    public async Task SaveQueue_MixedRowsNeedExplicitConsentAndExportKeepsEveryOccurrence()
    {
        var changing = new QueueRow(_outside);
        var rows = new List<QueueRow> { changing, new(_song), new(_outside), new(_song) };
        var pending = _playlists.PreviewQueueAsync(rows);
        changing.UpdateTrack(_song);
        rows.Clear();
        var selection = (await pending).Manual;
        Assert.Equal(2, selection.OutsideCount);
        Assert.Equal([_song.FilePath, _song.FilePath], selection.LibraryPaths);
        Assert.Equal([_outside, _song, _outside, _song], selection.Tracks);
        int changes = 0;
        _playlists.Changed += (_, _) => changes++;
        Assert.Null(await _playlists.SaveQueueAsync("Partial", selection, false));
        Assert.Null(await _playlists.SaveQueueAsync("  ", selection, true));
        Assert.Empty(_playlists.GetAll());
        Assert.Equal(0, changes);
        var export = M3uPlaylist.Export(selection.Tracks, "全部", _root);
        var paths = export.Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith('#'));
        Assert.Equal(["Music2/song.flac", "Music/song.flac", "Music2/song.flac", "Music/song.flac"], paths);
        var id = await _playlists.SaveQueueAsync("Library only", selection, true);
        Assert.NotNull(id);
        Assert.Equal(selection.LibraryPaths, _playlists.GetEntries(id.Value).Select(e => e.Track.FilePath));
        Assert.Equal(1, changes);
        Assert.Single(_db.GetFolders());
        Assert.Equal(1, _db.CountTracks());
    }

    [Fact]
    public async Task SaveQueue_AutoplayIsOptionalEvenWhenRowsWereDraggedBetweenManualSongs()
    {
        var preview = await _playlists.PreviewQueueAsync(new QueueRow[]
        {
            new(_song), new(_outside, true), new(_song), new(_song, true)
        });
        Assert.Equal(2, preview.AutoplayCount);
        Assert.Equal([_song, _song], preview.Manual.Tracks);
        Assert.True(preview.Manual.CanSave(false));
        Assert.Equal([_song, _outside, _song, _song], preview.All.Tracks);
        Assert.False(preview.All.CanSave(false));
        Assert.Equal(1, preview.All.OutsideCount);
        Assert.Equal(3, preview.All.LibraryPaths.Count);
        Assert.NotNull(await _playlists.SaveQueueAsync("Manual", preview.Manual, false));
        Assert.Equal(2, _playlists.GetEntries(Assert.Single(_playlists.GetHeaders()).Id).Count);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("outside")]
    [InlineData("autoplay")]
    public async Task SaveQueue_NoEligibleRowsNeverCreatesAnEmptyPlaylist(string kind)
    {
        QueueRow[] rows = kind switch
        {
            "outside" => [new(_outside), new(_outside)],
            "autoplay" => [new(_song, true)],
            _ => []
        };
        var preview = await _playlists.PreviewQueueAsync(rows);
        Assert.False(preview.Manual.CanSave(true));
        Assert.Null(await _playlists.SaveQueueAsync("Empty", preview.Manual, true));
        Assert.Empty(_playlists.GetAll());
        Assert.Equal(kind == "autoplay", preview.All.CanSave(false));
    }

    [Fact]
    public async Task SaveQueue_LibraryChangedAfterPreviewRollsBackTheEntireWrite()
    {
        _db.AddFolder(_outside.FolderPath);
        new LibraryScanner(_db).Scan();
        var preview = await _playlists.PreviewQueueAsync(new QueueRow[] { new(_song), new(_outside), new(_song) });
        Assert.True(preview.All.CanSave(false));
        _db.RemoveFolder(_outside.FolderPath);
        int changes = 0;
        _playlists.Changed += (_, _) => changes++;
        Assert.Null(await _playlists.SaveQueueAsync("Lost", preview.All, false));
        Assert.Equal(0, changes);
        Assert.Empty(_playlists.GetAll());
        Assert.Empty(_db.GetPlaylistPaths(_playlists.Create("Empty")));
    }

    [Fact]
    public async Task SaveQueue_LargeQueueRetainsEveryOccurrenceAndPublishesOnce()
    {
        _db.AddFolder(_outside.FolderPath);
        new LibraryScanner(_db).Scan();
        var rows = Enumerable.Range(0, 4000)
            .Select(i => new QueueRow(i % 3 == 0 ? _song : _outside, i % 7 == 0)).ToArray();
        var preview = await _playlists.PreviewQueueAsync(rows);
        Assert.Equal(rows.Count(r => !r.IsAutoplay), preview.Manual.LibraryPaths.Count);
        Assert.Equal(rows.Length, preview.All.LibraryPaths.Count);
        int changes = 0;
        _playlists.Changed += (_, _) => changes++;

        var saved = await _playlists.SaveQueueAsync("Long queue", preview.All, false);
        Assert.NotNull(saved);
        var entries = _playlists.GetEntries(saved.Value);
        Assert.Equal(rows.Select(r => r.Track.FilePath), entries.Select(e => e.Track.FilePath));
        Assert.Equal(rows.Length, entries.Select(e => e.ItemId).Distinct().Count());
        Assert.Equal(1, changes);
        Assert.Equal(2, _db.CountTracks());
        Assert.Empty(_db.GetRecentPlays());
    }

    [Fact]
    public async Task SaveQueue_OfflineFilesAndTagRereadsCountAsLibraryRowsAcrossBatches()
    {
        Directory.Move(_song.FolderPath, Path.Combine(_root, "Offline"));
        new LibraryScanner(_db).Scan();
        var rows = Enumerable.Range(0, 505)
            .Select(i => new QueueRow(_outside with { FilePath = Path.Combine(_root, $"outside-{i}.flac") }))
            .Append(new QueueRow(_song with { Id = 0 })).Append(new QueueRow(_song)).ToArray();
        var selection = (await _playlists.PreviewQueueAsync(rows)).All;
        Assert.Equal(505, selection.OutsideCount);
        Assert.Equal(507, selection.Tracks.Count);
        var id = await _playlists.SaveQueueAsync("Offline", selection, true);
        Assert.NotNull(id);
        Assert.Equal([_song.FilePath, _song.FilePath], _db.GetPlaylistPaths(id.Value));
    }
}
