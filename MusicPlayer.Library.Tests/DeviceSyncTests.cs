namespace MusicPlayer.Library.Tests;

/// <summary>Sync seluruh library dengan "perangkat" (folder sementara), lewat DeviceSync.</summary>
[Collection("Organize")] // juga memanggil LibraryOrganizer.Apply (lihat LibraryOrganizerApplyTests)
public sealed class DeviceSyncTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MusicPlayer.Library.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _library;
    private readonly string _device;

    public DeviceSyncTests()
    {
        _library = Path.Combine(_root, "music", "Japan");
        _device = Path.Combine(_root, "device");
        Directory.CreateDirectory(_library);
        Directory.CreateDirectory(_device);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task OldCopyInAnotherFolder_IsReplacedAtThePcPath_AndThePlaylistFollows()
    {
        var track = Song(Path.Combine(_library, "YOASOBI", "THE BOOK 2", "02 三原色.flac"), "三原色", "YOASOBI", "THE BOOK 2", 2);
        string old = Path.Combine(_device, "Japan", "YOASOBI", "THE BOOK 2 [FLAC]", "002-三原色.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.Copy(track.FilePath, old);
        Tag(old, "三原色", "YOASOBI", "THE BOOK 2", 2);
        File.WriteAllText(Path.Combine(_device, "Mix.m3u"), "#EXTM3U\r\nJapan/YOASOBI/THE BOOK 2 [FLAC]/002-三原色.flac\r\n");

        var state = Analyze(track);
        var song = Assert.Single(state.Songs);
        Assert.Equal(DeviceSongStatus.NeedsUpdate, song.Status);

        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        string target = Path.Combine(_device, "Japan", "YOASOBI", "THE BOOK 2", "02 三原色.flac");
        Assert.Equal(1, result.Copied);
        Assert.True(File.Exists(target));
        Assert.False(File.Exists(old));
        Assert.False(Directory.Exists(Path.GetDirectoryName(old))); // folder lama yang kosong ikut dihapus
        Assert.Contains("Japan/YOASOBI/THE BOOK 2/02 三原色.flac", File.ReadAllText(Path.Combine(_device, "Mix.m3u")));
        Assert.Equal(DeviceSongStatus.Synced, Assert.Single(Analyze(track).Songs).Status);
    }

    [Fact]
    public async Task NewSong_IsCopied_AndAfterwardsSynced()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);

        var state = Analyze(track);
        Assert.Equal(DeviceSongStatus.PcOnly, Assert.Single(state.Songs).Status);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.Equal(DeviceSongStatus.Synced, Assert.Single(Analyze(track).Songs).Status);
    }

    [Fact]
    public async Task NewLyricsForASyncedSong_AreSentWithoutCopyingTheSongAgain()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        var state = Analyze(track);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".lrc"), "[00:01.00]x");

        state = Analyze(track);
        Assert.Equal(DeviceSongStatus.Synced, Assert.Single(state.Songs).Status);
        Assert.Single(state.NewLyrics);
        var result = await DeviceSync.SendAsync(state, [], null, null, CancellationToken.None, includeNewLyrics: true);

        Assert.Equal(0, result.Copied);
        Assert.True(File.Exists(Path.Combine(_device, "Japan", "a.lrc")));
    }

    [Fact]
    public void SongsOnlyOnTheDevice_AreListed()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        string other = Path.Combine(_device, "Japan", "RADWIMPS", "x.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.Copy(track.FilePath, other);
        Tag(other, "前前前世", "RADWIMPS", "君の名は。", 3);

        var state = Analyze(track);

        Assert.Equal(Path.Combine("Japan", "RADWIMPS", "x.flac"), Assert.Single(state.DeviceOnly).RelativePath);
    }

    [Fact]
    public async Task DeviceOnlySongs_AreCopiedIntoTheMatchingLibraryFolder_OrTheChosenOne()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        string japan = Path.Combine(_device, "Japan", "RADWIMPS", "01 前前前世.flac");
        string niki = Path.Combine(_device, "NIKI", "BUZZ", "01 Afraid.flac");
        foreach (var (path, title) in new[] { (japan, "前前前世"), (niki, "Afraid") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(track.FilePath, path);
            Tag(path, title, "X", "Y", 1);
        }
        File.WriteAllText(Path.ChangeExtension(japan, ".lrc"), "[00:01.00]x");
        var state = Analyze(track);

        var withoutChoice = DeviceSync.PlanImport(state.DeviceOnly, _device, [_library], null);
        Assert.Single(withoutChoice.Items);
        Assert.Equal(Path.Combine("NIKI", "BUZZ", "01 Afraid.flac"), Assert.Single(withoutChoice.Unmapped).RelativePath);

        string english = Path.Combine(_root, "music", "English");
        var plan = DeviceSync.PlanImport(state.DeviceOnly, _device, [_library], english);
        Assert.Equal(2, await DeviceSync.ImportAsync(state, plan, null, CancellationToken.None));

        Assert.True(File.Exists(Path.Combine(_library, "RADWIMPS", "01 前前前世.flac")));
        Assert.True(File.Exists(Path.Combine(_library, "RADWIMPS", "01 前前前世.lrc")));
        Assert.True(File.Exists(Path.Combine(english, "NIKI", "BUZZ", "01 Afraid.flac")));
        Assert.True(File.Exists(japan)); // perangkat tidak diubah

        // Sesudahnya lagu-lagu itu dikenali sebagai pasangan library-nya
        string imported = Path.Combine(_library, "RADWIMPS", "01 前前前世.flac");
        var importedTrack = TagReader.Read(imported, FileStamp.From(new FileInfo(imported)), out _);
        Assert.Equal(DeviceSongStatus.Synced, Analyze(importedTrack).Songs.Single().Status);
    }

    [Fact]
    public void ImportNeverOverwritesALibraryFile()
    {
        // Nama file sama, lagu lain (durasinya jauh berbeda): bukan pasangan, dan tidak boleh menimpa lagu library
        string path = Path.Combine(_library, "RADWIMPS", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Wav(10));
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        string there = Path.Combine(_device, "Japan", "RADWIMPS", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(there)!);
        File.WriteAllBytes(there, Wav(60));

        var state = Analyze(track);
        var plan = DeviceSync.PlanImport(state.DeviceOnly, _device, [_library], null);

        Assert.Empty(plan.Items);
        Assert.Single(plan.Conflicts);
    }

    [Fact]
    public async Task LibraryFolderOnTheDevice_IsNeverOverwrittenOrDeleted()
    {
        // Folder library kedua ada di perangkat itu sendiri, dan berisi lagu yang sama dengan lagu di PC
        var pc = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        string onDeviceLibrary = Path.Combine(_device, "Music");
        string libraryFile = Path.Combine(onDeviceLibrary, "a.flac");
        Directory.CreateDirectory(onDeviceLibrary);
        File.Copy(pc.FilePath, libraryFile);
        byte[] before = File.ReadAllBytes(libraryFile);

        var manifest = DeviceManifest.Load(_device);
        DeviceCopy.RefreshIndex(_device, manifest);
        var state = DeviceSync.Analyze([pc], [_library, onDeviceLibrary], _device, manifest);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.Equal(before, File.ReadAllBytes(libraryFile));
        Assert.False(File.Exists(Path.Combine(_device, "Japan", "a.flac"))); // sudah ada di sana, tidak disalin dobel
    }

    [Fact]
    public async Task CancelledInTheMiddle_FinishedSongsAreStillCleanedUp_AndPlaylistsFollow()
    {
        var first = Song(Path.Combine(_library, "X", "01 a.flac"), "a", "X", "X", 1);
        var second = Song(Path.Combine(_library, "X", "02 b.flac"), "b", "X", "X", 2);
        string oldFirst = OldCopy(first, Path.Combine(_device, "Japan", "X [FLAC]", "01. a.flac"));
        string oldSecond = OldCopy(second, Path.Combine(_device, "Japan", "X [FLAC]", "02. b.flac"));
        File.WriteAllText(Path.Combine(_device, "Mix.m3u"), "Japan/X [FLAC]/01. a.flac\r\nJapan/X [FLAC]/02. b.flac\r\n");

        var state = Analyze(first, second);
        using var cancel = new CancellationTokenSource();
        var progress = new Sync<DeviceCopyProgress>(p => { if (p.FileName.StartsWith("02")) cancel.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DeviceSync.SendAsync(state, state.Songs, null, progress, cancel.Token));

        Assert.False(File.Exists(oldFirst));                                    // selesai: versi lama dihapus
        Assert.True(File.Exists(oldSecond));                                    // belum: versi lama tetap
        string playlist = File.ReadAllText(Path.Combine(_device, "Mix.m3u"));
        Assert.Contains("Japan/X/01 a.flac", playlist);
        Assert.Contains("Japan/X [FLAC]/02. b.flac", playlist);
        Assert.Empty(Directory.EnumerateFiles(_device, "*.copying.*", SearchOption.AllDirectories));
    }

    private (Track Track, string Old, string Target) RelocatedSong()
    {
        var track = Song(Path.Combine(_library, "New", "song.flac"), "Song", "Artist", "Album", 1);
        string old = OldCopy(track, Path.Combine(_device, "Old", "song.flac"));
        string target = Path.Combine(_device, "Japan", "New", "song.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(Path.Combine(_device, "Mix.m3u"), "Old/song.flac\r\n");
        return (track, old, target);
    }

    private static string Lrc(string audio) => Path.ChangeExtension(audio, ".lrc");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Relocating_PreservesDeviceLyricsByteForByte_AndCanBeRepeated(bool onPc, bool atTarget)
    {
        var (track, old, target) = RelocatedSong();
        byte[] lyrics = [0xff, 0xfe, 0x41, 0, 13, 0, 10, 0];
        File.WriteAllBytes(Lrc(old), lyrics);
        if (onPc) File.WriteAllBytes(Lrc(track.FilePath), lyrics);
        if (atTarget) File.WriteAllBytes(Lrc(target), lyrics);
        var state = Analyze(track);
        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, default, includeNewLyrics: true);

        Assert.Equal((1, 1), (result.Copied, result.Removed));
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(Lrc(old)));
        Assert.Equal(lyrics, File.ReadAllBytes(Lrc(target)));
        Assert.Equal(onPc, File.Exists(Lrc(track.FilePath)));
        Assert.Contains("Japan/New/song.flac", File.ReadAllText(Path.Combine(_device, "Mix.m3u")));
        var again = Analyze(track);
        Assert.Equal(DeviceSongStatus.Synced, Assert.Single(again.Songs).Status);
        Assert.Empty(again.DeviceOnly);
        var retry = await DeviceSync.SendAsync(again, again.Songs, null, null, default, includeNewLyrics: true);
        Assert.Equal(0, retry.Copied);
        Assert.Equal(lyrics, File.ReadAllBytes(Lrc(target)));
    }

    [Theory]
    [InlineData("pc", "old", "destination")]
    [InlineData("one", "two", null)]
    [InlineData(null, "old", "destination")]
    [InlineData("pc", null, "destination")]
    public async Task DifferentLyrics_BlockOnlyTheConflictingSong(string? pc, string? device, string? destination)
    {
        var (track, old, target) = RelocatedSong();
        var other = Song(Path.Combine(_library, "another.flac"), "Another", "B", "Y", 1);
        if (pc is not null) File.WriteAllText(Lrc(track.FilePath), pc);
        if (device is not null) File.WriteAllText(Lrc(old), device);
        if (destination is not null) File.WriteAllText(Lrc(target), destination);
        var state = Analyze(track, other);
        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, default, includeNewLyrics: true);

        Assert.Equal((1, 0), (result.Copied, result.Removed));
        Assert.True(File.Exists(old));
        Assert.False(File.Exists(target));
        Assert.Equal(target, Assert.Single(result.Skipped));
        Assert.Equal(pc, File.Exists(Lrc(track.FilePath)) ? File.ReadAllText(Lrc(track.FilePath)) : null);
        Assert.Equal(device, File.Exists(Lrc(old)) ? File.ReadAllText(Lrc(old)) : null);
        Assert.Equal(destination, File.Exists(Lrc(target)) ? File.ReadAllText(Lrc(target)) : null);
        Assert.Equal("Old/song.flac\r\n", File.ReadAllText(Path.Combine(_device, "Mix.m3u")));
        Assert.Equal(DeviceSongStatus.NeedsUpdate, Assert.Single(Analyze(track).Songs).Status);
    }

    [Fact]
    public async Task CancelDuringLyrics_LeavesOldPairAndPlaylist_IntactAndRetryable()
    {
        var (track, old, target) = RelocatedSong();
        File.WriteAllText(Lrc(old), "original");
        File.WriteAllText(Lrc(track.FilePath), "original");
        using var cancel = new CancellationTokenSource();
        var progress = new Sync<DeviceCopyProgress>(p => { if (p.FileName.EndsWith(".lrc")) cancel.Cancel(); });
        var state = Analyze(track);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DeviceSync.SendAsync(state, state.Songs, null, progress, cancel.Token, includeNewLyrics: true));

        Assert.True(File.Exists(old));
        Assert.Equal("original", File.ReadAllText(Lrc(old)));
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(Lrc(target)));
        Assert.Empty(Directory.EnumerateFiles(_device, "*.copying.*", SearchOption.AllDirectories));
        Assert.Equal("Old/song.flac\r\n", File.ReadAllText(Path.Combine(_device, "Mix.m3u")));
        var retry = Analyze(track);
        var result = await DeviceSync.SendAsync(retry, retry.Songs, null, null, default);
        Assert.Equal((1, 1), (result.Copied, result.Removed));
        Assert.Equal("original", File.ReadAllText(Lrc(target)));
    }

    [Fact]
    public async Task ManifestWriteFailure_LeavesOldPairAndPlaylistIntact()
    {
        var (track, old, target) = RelocatedSong();
        File.WriteAllText(Lrc(old), "only copy");
        var state = Analyze(track);
        Directory.CreateDirectory(Path.Combine(_device, DeviceManifest.FileName));
        var error = await Record.ExceptionAsync(() => DeviceSync.SendAsync(state, state.Songs, null, null, default));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.Message);
        Assert.True(File.Exists(old));
        Assert.Equal("only copy", File.ReadAllText(Lrc(old)));
        Assert.Equal("Old/song.flac\r\n", File.ReadAllText(Path.Combine(_device, "Mix.m3u")));
        Assert.Empty(Directory.EnumerateFiles(_device, "*.tmp", SearchOption.AllDirectories));
        if (File.Exists(target))
            Assert.Equal("only copy", File.ReadAllText(Lrc(target)));
    }

    [Fact]
    public async Task PlaylistWriteFailure_LeavesBothPairsAndTheOriginalPlaylistIntact()
    {
        var (track, old, target) = RelocatedSong();
        File.WriteAllText(Lrc(old), "words");
        string playlist = Path.Combine(_device, "Mix.m3u");
        File.WriteAllText(playlist + ".tmp", "unrelated");
        var state = Analyze(track);
        using (File.Open(playlist, FileMode.Open, FileAccess.Read, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => DeviceSync.SendAsync(state, state.Songs, null, null, default));

        Assert.True(File.Exists(old));
        Assert.True(File.Exists(target));
        Assert.Equal("words", File.ReadAllText(Lrc(old)));
        Assert.Equal("words", File.ReadAllText(Lrc(target)));
        Assert.Equal("Old/song.flac\r\n", File.ReadAllText(playlist));
        Assert.Equal("unrelated", File.ReadAllText(playlist + ".tmp"));
    }

    [Fact]
    public async Task DeviceLyricsEditedDuringCopy_StopTheTransferEvenAtTheSameLength()
    {
        var (track, old, target) = RelocatedSong();
        File.WriteAllText(Lrc(old), "first");
        File.WriteAllText(Lrc(track.FilePath), "first");
        var state = Analyze(track);
        var progress = new Sync<DeviceCopyProgress>(p =>
        {
            if (p.FileName.EndsWith(".lrc"))
                File.WriteAllText(Lrc(old), "later");
        });
        await Assert.ThrowsAsync<IOException>(() => DeviceSync.SendAsync(state, state.Songs, null, progress, default));
        Assert.True(File.Exists(old));
        Assert.Equal("later", File.ReadAllText(Lrc(old)));
        Assert.False(File.Exists(target));
        Assert.Equal("first", File.ReadAllText(Lrc(track.FilePath)));
        Assert.Empty(Directory.EnumerateFiles(_device, "*.copying.*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task AudioDestinationTakenWhileSending_DoesNotAttachLyricsToAnotherSong()
    {
        var (track, old, target) = RelocatedSong();
        File.WriteAllText(Lrc(old), "still here");
        var state = Analyze(track);
        var progress = new Sync<DeviceCopyProgress>(p =>
        {
            if (p.FileName.EndsWith(".lrc") && !File.Exists(target))
                File.WriteAllText(target, "unrelated file");
        });
        await Assert.ThrowsAsync<IOException>(() => DeviceSync.SendAsync(state, state.Songs, null, progress, default));
        Assert.Equal("unrelated file", File.ReadAllText(target));
        Assert.False(File.Exists(Lrc(target)));
        Assert.True(File.Exists(old));
        Assert.Equal("still here", File.ReadAllText(Lrc(old)));
        Assert.Empty(Directory.EnumerateFiles(_device, "*.copying.*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task LockedAudio_RestoresPreviousManagedLyrics()
    {
        var track = Song(Path.Combine(_library, "song.flac"), "Song", "Artist", "Album", 1);
        File.WriteAllText(Lrc(track.FilePath), "original");
        var state = Analyze(track);
        string target = Assert.Single(state.Songs).Target;
        await DeviceSync.SendAsync(state, state.Songs, null, null, default);
        var before = File.ReadAllBytes(target);
        File.SetLastWriteTimeUtc(track.FilePath, DateTime.UtcNow.AddMinutes(1));
        File.WriteAllText(Lrc(track.FilePath), "changed");
        var updated = Analyze(track);
        Assert.Equal(DeviceSongStatus.NeedsUpdate, Assert.Single(updated.Songs).Status);
        using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Record.ExceptionAsync(() => DeviceSync.SendAsync(updated, updated.Songs, null, null, default));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.Message);
        }
        Assert.Equal(before, File.ReadAllBytes(target));
        Assert.Equal("original", File.ReadAllText(Lrc(target)));
        Assert.Equal("changed", File.ReadAllText(Lrc(track.FilePath)));
        Assert.Empty(Directory.EnumerateFiles(_device, "*.copying.*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CancelBetweenBatches_PreviousBatchStaysSynced_OnlyRemainingSongIsRetried()
    {
        var tracks = Enumerable.Range(1, DeviceSync.BatchSize + 1)
            .Select(i => Song(Path.Combine(_library, $"song-{i}.flac"), $"Song {i}", "B", "C", i)).ToArray();
        var state = Analyze(tracks);
        using var cts = new CancellationTokenSource();
        var progress = new Sync<DeviceCopyProgress>(p => { if (p.FileNumber > DeviceSync.BatchSize) cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DeviceSync.SendAsync(state, state.Songs, null, progress, cts.Token));
        var retry = Analyze(tracks);
        Assert.Equal(DeviceSync.BatchSize, retry.Songs.Count(s => s.Status == DeviceSongStatus.Synced));
        Assert.Single(retry.Songs, s => s.Status == DeviceSongStatus.PcOnly);
        var sent = await DeviceSync.SendAsync(retry, retry.Songs, null, null, default);
        Assert.Equal(1, sent.Copied);
        Assert.All(Analyze(tracks).Songs, song => Assert.Equal(DeviceSongStatus.Synced, song.Status));
    }

    [Fact]
    public async Task DevicePlaylist_UsesOnlyConfirmedEntries_PreservesOrderAndDuplicates()
    {
        var (track, old, target) = RelocatedSong();
        var missing = Song(Path.Combine(_library, "missing.flac"), "Gone", "A", "A", 1);
        var good = Song(Path.Combine(_library, "good.flac"), "Here", "B", "B", 2);
        var state = Analyze(track, missing, good);
        var selected = state.Songs.Single(s => s.Track.FilePath == good.FilePath);
        var rejected = state.Songs.Single(s => s.Track.FilePath == missing.FilePath);
        var send = await DeviceSync.SendAsync(state, [selected], null, null, default);
        var writer = new DevicePlaylistWriter(state, send with { Rejected = [target, rejected.Target] });
        var saved = await writer.WriteAsync("Verified", [track, good, missing, good], default);

        Assert.Equal((1, 1), (saved.Omitted, saved.KeptOld));
        Assert.Equal([old, selected.Target, selected.Target], M3uPlaylist.ParsePaths(File.ReadAllText(saved.Path!), _device));
        // Saat salinan lama hilang setelah perbandingan, jangan buat playlist kosong atau hilangkan daftar lama.
        File.Delete(old);
        var previous = File.ReadAllBytes(saved.Path!);
        var none = await writer.WriteAsync("Verified", [track, missing], default);
        Assert.Null(none.Path);
        Assert.Equal(2, none.Omitted);
        Assert.Equal(previous, File.ReadAllBytes(saved.Path!));
    }

    [Fact]
    public async Task SendingOnePlaylist_SendsItsMissingLyricsWithoutTouchingOtherSongs()
    {
        var a = Song(Path.Combine(_library, "a.flac"), "Song A", "B", "X", 1);
        var b = Song(Path.Combine(_library, "b.flac"), "Song B", "B", "X", 2);
        var state = Analyze(a, b);
        await DeviceSync.SendAsync(state, state.Songs, null, null, default);
        File.WriteAllText(Lrc(a.FilePath), "first");
        File.WriteAllText(Lrc(b.FilePath), "second");
        var selection = DevicePlaylistWriter.SelectTracks(Analyze(a, b), [a, a]);
        Assert.Single(selection.Songs);
        var result = await DeviceSync.SendAsync(selection, selection.Songs, null, null, default, includeNewLyrics: true);
        Assert.Equal((0, 1), (result.Copied, result.LyricsSent));
        Assert.Equal("first", File.ReadAllText(Path.Combine(_device, "Japan", "a.lrc")));
        Assert.False(File.Exists(Path.Combine(_device, "Japan", "b.lrc")));
    }

    [Fact]
    public async Task PlaylistShortcut_PreservesUnownedFiles_AndAllocatesStableNamesForCollisions()
    {
        var (track, old, target) = RelocatedSong();
        var manifest = new DeviceManifest();
        DeviceCopy.RefreshIndex(_device, manifest);
        var plan = DeviceCopy.Plan([track, track], [_library], _device, manifest);
        var state = DeviceSync.FromPlaylistPlan(plan, manifest, [_library]);
        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, default, includeNewLyrics: true);
        Assert.Equal(0, result.Copied);
        Assert.True(File.Exists(old));
        Assert.False(File.Exists(target));
        string unowned = Path.Combine(_device, "A_B.m3u");
        string other = Path.Combine(_device, "A_B (2).m3u");
        File.WriteAllText(unowned, "Old/song.flac");
        File.WriteAllText(other, "#PLAYLIST:Other\r\n");
        for (int i = 0; i < 2; i++)
        {
            var writer = new DevicePlaylistWriter(state, result);
            var second = i == 1 ? await writer.WriteAsync("A_B", [track], default) : null;
            var first = await writer.WriteAsync("A/B", [track, track], default);
            second ??= await writer.WriteAsync("A_B", [track], default);
            Assert.Equal("A_B (3).m3u", Path.GetFileName(first.Path));
            Assert.Equal("A_B (4).m3u", Path.GetFileName(second.Path));
            Assert.Equal([old, old], M3uPlaylist.ParsePaths(File.ReadAllText(first.Path!), _device));
            Assert.Equal("A/B", M3uPlaylist.ReadTitle(File.ReadAllText(first.Path!)));
            Assert.True(File.ReadAllBytes(second.Path!).AsSpan().StartsWith("#EXTM3U"u8));
        }
        Assert.Equal("Old/song.flac", File.ReadAllText(unowned));
        Assert.Equal("#PLAYLIST:Other\r\n", File.ReadAllText(other));
    }

    [Fact]
    public async Task CancelledPlaylist_LeavesExistingM3uAndUnrelatedTemporaryFileAlone()
    {
        var track = Song(Path.Combine(_library, "song.flac"), "Song", "Artist", "Album", 1);
        var state = Analyze(track);
        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, default);
        string path = Path.Combine(_device, "Saved.m3u");
        File.WriteAllText(path, "#PLAYLIST:Saved\r\nold");
        File.WriteAllText(path + ".tmp", "mine");
        var writer = new DevicePlaylistWriter(state, result);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            writer.WriteAsync("Saved", [track], new CancellationToken(canceled: true)));
        Assert.Equal("#PLAYLIST:Saved\r\nold", File.ReadAllText(path));
        Assert.Equal(path, (await writer.WriteAsync("Saved", [track], default)).Path);
        Assert.Contains("Japan/song.flac", File.ReadAllText(path));
        Assert.Equal("mine", File.ReadAllText(path + ".tmp"));
    }

    [Fact]
    public async Task ExistingIdenticalLyrics_AreNotClaimedByCopyingAudio()
    {
        var track = Song(Path.Combine(_library, "same.flac"), "Song", "Artist", "Album", 1);
        File.WriteAllText(Lrc(track.FilePath), "same");
        var state = Analyze(track);
        var target = Lrc(Assert.Single(state.Songs).Target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "same");
        await DeviceSync.SendAsync(state, state.Songs, null, null, default);
        File.WriteAllText(Lrc(track.FilePath), "PC edit");
        var second = Analyze(track);
        var result = await DeviceSync.SendAsync(second, [], null, null, default, includeNewLyrics: true);
        Assert.Equal(target, Assert.Single(result.LyricsConflicts));
        Assert.Equal("same", File.ReadAllText(target));
    }

    [Fact]
    public async Task ManagedLyrics_CanUpdateUntilTheDeviceVersionChanges()
    {
        var track = Song(Path.Combine(_library, "song.flac"), "Song", "Artist", "Album", 1);
        File.WriteAllText(Lrc(track.FilePath), "original");
        var state = Analyze(track);
        string there = Lrc(Assert.Single(state.Songs).Target);
        await DeviceSync.SendAsync(state, state.Songs, null, null, default);
        File.WriteAllText(Lrc(track.FilePath), "PC revision");
        var update = Analyze(track);
        var result = await DeviceSync.SendAsync(update, [], null, null, default, includeNewLyrics: true);
        Assert.Equal(1, result.LyricsSent);
        Assert.Equal("PC revision", File.ReadAllText(there));

        File.WriteAllText(there, "device edit");
        File.WriteAllText(Lrc(track.FilePath), "PC revision 2");
        var retry = Analyze(track);
        result = await DeviceSync.SendAsync(retry, [], null, null, default, includeNewLyrics: true);
        Assert.Equal(there, Assert.Single(result.LyricsConflicts));
        Assert.Equal(0, result.LyricsSent);
        Assert.Equal("device edit", File.ReadAllText(there));
    }

    [Fact]
    public async Task LockedPlaylist_BlocksFastRenameUntilItCanFollowTheNewLocation()
    {
        var track = Song(Path.Combine(_library, "original.flac"), "Song", "Artist", "Album", 1);
        File.WriteAllText(Lrc(track.FilePath), "words");
        var first = Analyze(track);
        await DeviceSync.SendAsync(first, first.Songs, null, null, default);
        string old = Assert.Single(first.Songs).Target;
        string list = Path.Combine(_device, "Mix.m3u");
        File.WriteAllText(list, "Japan/original.flac\r\n");
        var (renamed, moves) = RenameOnPc(track, Path.Combine(_library, "renamed.flac"));
        var state = Analyze(moves, renamed);
        Assert.True(Assert.Single(state.Songs).Moved);
        using (File.Open(list, FileMode.Open, FileAccess.Read, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => DeviceSync.SendAsync(state, state.Songs, null, null, default));
        Assert.True(File.Exists(old));
        Assert.Equal("words", File.ReadAllText(Lrc(old)));
        Assert.Equal("Japan/original.flac\r\n", File.ReadAllText(list));
        var retry = Analyze(moves, renamed);
        var result = await DeviceSync.SendAsync(retry, retry.Songs, null, null, default);
        Assert.Equal((1, 0), (result.Moved, result.Copied));
        Assert.Equal("Japan/renamed.flac\r\n", File.ReadAllText(list));
        Assert.Equal("words", File.ReadAllText(Lrc(Assert.Single(retry.Songs).Target)));
    }

    [Fact]
    public async Task MoveWithConflictingLyrics_DoesNotSplitTheOldPair()
    {
        var track = Song(Path.Combine(_library, "song.flac"), "Song", "Artist", "Album", 1);
        var state = Analyze(track);
        await DeviceSync.SendAsync(state, state.Songs, null, null, default);
        string old = Assert.Single(state.Songs).Target;
        File.WriteAllText(Lrc(old), "device");
        var (renamed, moves) = RenameOnPc(track, Path.Combine(_library, "renamed.flac"));
        var move = Analyze(moves, renamed);
        string target = Assert.Single(move.Songs).Target;
        File.WriteAllText(Lrc(target), "other");
        var result = await DeviceSync.SendAsync(move, move.Songs, null, null, default);
        Assert.Equal(0, result.Moved);
        Assert.Equal(Lrc(target), Assert.Single(result.LyricsConflicts));
        Assert.True(File.Exists(old));
        Assert.False(File.Exists(target));
        Assert.Equal("device", File.ReadAllText(Lrc(old)));
        Assert.Equal("other", File.ReadAllText(Lrc(target)));
    }

    [Fact]
    public async Task UpdatedSongWithNewLyrics_IsSentWithItsLyricsOnce()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        var state = Analyze(track);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Tag(track.FilePath, "A", "B", "C (Deluxe)", 1);
        File.SetLastWriteTimeUtc(track.FilePath, DateTime.UtcNow.AddMinutes(5));
        track = TagReader.Read(track.FilePath, FileStamp.From(new FileInfo(track.FilePath)), out _);
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".lrc"), "[00:01.00]x");

        state = Analyze(track);
        Assert.Equal(DeviceSongStatus.NeedsUpdate, Assert.Single(state.Songs).Status);
        Assert.Empty(state.NewLyrics); // lirik ikut bersama lagunya
        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None, includeNewLyrics: true);

        Assert.Equal(1, result.Copied);
        Assert.True(File.Exists(Path.Combine(_device, "Japan", "a.lrc")));
    }

    [Fact]
    public async Task Mp3WithSeveralArtists_IsVerifiedAfterItsTagIsRewritten()
    {
        string path = Path.Combine(_library, "a.mp3");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.mp3"), path);
        using (var file = TagLib.File.Create(path))
        {
            file.Tag.Title = "Thunderstruck";
            file.Tag.Performers = ["AC/DC"];
            file.Tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(new byte[] { 0xFF, 0xD8, 0xFF, 0xC2, 0x00, 0x11, 0x08, 0x05, 0x78, 0x05, 0x78, 0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01, 0xFF, 0xD9 })) { Type = TagLib.PictureType.FrontCover }];
            file.Save();
        }
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);

        var state = Analyze(track);
        var result = await DeviceSync.SendAsync(state, state.Songs, _ => Task.FromResult<byte[]?>([0xFF, 0xD8, 0xFF, 0xD9]), null, CancellationToken.None);

        Assert.Equal(1, result.Copied);
    }

    [Fact]
    public async Task SongImportedIntoAChosenFolder_IsSyncedAfterwards()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        string niki = Path.Combine(_device, "NIKI", "BUZZ", "01 Afraid.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(niki)!);
        File.Copy(track.FilePath, niki);
        Tag(niki, "Afraid", "NIKI", "BUZZ", 1);
        string english = Path.Combine(_root, "music", "English");

        var state = Analyze(track);
        var plan = DeviceSync.PlanImport(state.DeviceOnly, _device, [_library], english);
        await DeviceSync.ImportAsync(state, plan, null, CancellationToken.None);

        string imported = Path.Combine(english, "NIKI", "BUZZ", "01 Afraid.flac");
        var importedTrack = TagReader.Read(imported, FileStamp.From(new FileInfo(imported)), out _);
        var manifest = DeviceManifest.Load(_device);
        DeviceCopy.RefreshIndex(_device, manifest);
        var after = DeviceSync.Analyze([track, importedTrack], [_library, english], _device, manifest);

        Assert.Equal(DeviceSongStatus.Synced, after.Songs.Single(s => s.Track.FilePath == imported).Status);
    }

    [Fact]
    public async Task PlaylistsThatArentUtf8_AreLeftAlone_AndRootRelativeLinesAreUpdated()
    {
        var track = Song(Path.Combine(_library, "X", "01 a.flac"), "a", "X", "X", 1);
        OldCopy(track, Path.Combine(_device, "Japan", "X [FLAC]", "01. a.flac"));
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var shiftJis = System.Text.Encoding.GetEncoding(932);
        byte[] legacy = shiftJis.GetBytes("#EXTINF:1,夜に駆ける\r\nJapan/X [FLAC]/01. a.flac\r\n");
        File.WriteAllBytes(Path.Combine(_device, "Old.m3u"), legacy);
        File.WriteAllText(Path.Combine(_device, "Root.m3u"), "/Japan/X [FLAC]/01. a.flac\r\n");

        var state = Analyze(track);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.Equal(legacy, File.ReadAllBytes(Path.Combine(_device, "Old.m3u")));
        Assert.Contains("/Japan/X/01 a.flac", File.ReadAllText(Path.Combine(_device, "Root.m3u")));
    }

    private static string OldCopy(Track track, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(track.FilePath, path);
        return path;
    }

    private sealed class Sync<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    [Fact]
    public async Task AnotherSongWithTheSameFileName_IsNeverDeleted()
    {
        // "Japan\Other\Disc 1\01.flac" di perangkat adalah lagu lain (judul, artis, album berbeda) dengan nama file, durasi,
        // dan nama folder induk yang sama dengan lagu library "Mine\Disc 1\01.flac"
        var mine = Song(Path.Combine(_library, "Mine", "Disc 1", "01.flac"), "Mine", "Me", "My Album", 1);
        string other = Path.Combine(_device, "Japan", "Other", "Disc 1", "01.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.Copy(mine.FilePath, other);
        Tag(other, "Something Else", "Someone", "Their Album", 1);
        File.WriteAllText(Lrc(other), "other song");

        var state = Analyze(mine);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.True(File.Exists(other));
        Assert.Equal("other song", File.ReadAllText(Lrc(other)));
        Assert.False(File.Exists(Path.Combine(_device, "Japan", "Mine", "Disc 1", "01.lrc")));
        Assert.True(File.Exists(Path.Combine(_device, "Japan", "Mine", "Disc 1", "01.flac")));
    }

    [Fact]
    public async Task CopyThatFailsVerification_NeverReplacesTheFileOnTheDevice()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        var state = Analyze(track);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);
        string copy = Path.Combine(_device, "Japan", "a.flac");
        byte[] before = File.ReadAllBytes(copy);

        // Lagu di PC berubah, dan salinan barunya rusak (cover yang "dikecilkan" mengganti judulnya)
        Tag(track.FilePath, "A", "B", "C (Deluxe)", 1);
        File.SetLastWriteTimeUtc(track.FilePath, DateTime.UtcNow.AddMinutes(5));
        track = TagReader.Read(track.FilePath, FileStamp.From(new FileInfo(track.FilePath)), out _);
        state = Analyze(track);
        var manifest = state.Manifest;
        var plan = new DeviceCopyPlan(state.Root, [new DeviceCopyItem(track.FilePath, copy, track.FileSize, IsSong: true, Overwrite: true)],
            [new DevicePlaylistEntry(track, copy)], 0, 1, 0, 0, []);

        // Ditolak: salinannya dibuang, lagu itu dilewati, dan tidak dicatat sebagai salinan baru
        await DeviceCopy.CopyAsync(plan, manifest, null, null, CancellationToken.None, accept: (_, _) => false);
        Assert.NotEqual(File.GetLastWriteTimeUtc(track.FilePath).Ticks, manifest.Copies[Path.Combine("Japan", "a.flac")].SourceModifiedUtcTicks);

        Assert.Equal(before, File.ReadAllBytes(copy));
        Assert.Empty(Directory.EnumerateFiles(_device, "*.copying.*", SearchOption.AllDirectories));
    }

    [Fact]
    public void SongAlreadyInALibraryFolderOnTheDevice_IsNotCopiedAgain()
    {
        var pc = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        string onDeviceLibrary = Path.Combine(_device, "Vocaloid");
        Directory.CreateDirectory(onDeviceLibrary);
        File.Copy(pc.FilePath, Path.Combine(onDeviceLibrary, "a.flac"));

        var manifest = DeviceManifest.Load(_device);
        DeviceCopy.RefreshIndex(_device, manifest);
        var state = DeviceSync.Analyze([pc], [_library, onDeviceLibrary], _device, manifest);

        var song = Assert.Single(state.Songs);
        Assert.Equal(DeviceSongStatus.Synced, song.Status);
        Assert.Empty(manifest.Copies); // file library tidak pernah dicatat sebagai salinan
    }

    [Fact]
    public async Task AnotherSongByTheSameArtist_WithTheSameFileName_IsNeverDeleted()
    {
        var songA = Song(Path.Combine(_library, "Artist", "Album A", "Disc 1", "01.flac"), "Song A", "Artist", "Album A", 1);
        string songB = Path.Combine(_device, "Japan", "Artist", "Album B", "Disc 1", "01.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(songB)!);
        File.Copy(songA.FilePath, songB);
        Tag(songB, "Song B", "Artist", "Album B", 1);

        var state = Analyze(songA);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.True(File.Exists(songB));
    }

    [Fact]
    public async Task UntaggedSongInAnotherFolder_IsNeverDeleted()
    {
        string path = Path.Combine(_library, "Album A", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Wav(10));
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        string other = Path.Combine(_device, "Japan", "Album B", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(other, Wav(10));

        var state = Analyze(track);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task UnreadableSong_IsCopiedAsIs_AndDoesNotBlockTheOthers()
    {
        string broken = Path.Combine(_library, "01 broken.mp3");
        File.WriteAllBytes(broken, [1, 2, 3, 4, 5, 6, 7, 8]);
        var brokenTrack = new Track { FilePath = broken, FolderPath = _library, Title = "broken", FileSize = 8 };
        var good = Song(Path.Combine(_library, "02 good.flac"), "Good", "B", "C", 2);

        var state = Analyze(brokenTrack, good);
        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(_device, "Japan", "02 good.flac")));
        Assert.True(File.Exists(Path.Combine(_device, "Japan", "01 broken.mp3")));
        Assert.Equal(2, result.Copied);
    }

    [Fact]
    public async Task IntroFromAnotherAlbumByTheSameArtist_IsNeverDeleted()
    {
        var mine = Song(Path.Combine(_library, "Artist", "Album A", "01 Intro.flac"), "Intro", "Artist", "Album A", 1);
        string other = Path.Combine(_device, "Japan", "Artist", "Album B", "01 Intro.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.Copy(mine.FilePath, other);
        Tag(other, "Intro", "Artist", "Album B", 1);

        var state = Analyze(mine);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task RejectedSong_LeavesNoLyricsBehind_AndIsReported()
    {
        var track = Song(Path.Combine(_library, "Album", "01 a.flac"), "A", "B", "Album", 1);
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".lrc"), "[00:01.00]x");
        var state = Analyze(track);

        // Cover "dikecilkan" yang mengganti isi salinan sehingga tidak lagi cocok: diuji lewat DeviceCopy langsung
        var plan = new DeviceCopyPlan(state.Root,
            [
                new DeviceCopyItem(track.FilePath, Path.Combine(_device, "Japan", "Album", "01 a.flac"), track.FileSize, IsSong: true, Overwrite: false),
                new DeviceCopyItem(Path.ChangeExtension(track.FilePath, ".lrc"), Path.Combine(_device, "Japan", "Album", "01 a.lrc"), 11, IsSong: false, Overwrite: false),
            ],
            [new DevicePlaylistEntry(track, Path.Combine(_device, "Japan", "Album", "01 a.flac"))], 0, 1, 0, 0, []);
        await DeviceCopy.CopyAsync(plan, state.Manifest, null, null, CancellationToken.None, accept: (_, _) => false);

        Assert.False(File.Exists(Path.Combine(_device, "Japan", "Album", "01 a.lrc")));
        Assert.False(File.Exists(Path.Combine(_device, "Japan", "Album", "01 a.flac")));
    }

    [Fact]
    public async Task SongRenamedOnThePc_IsMovedOnTheDevice_WithoutCopyingAgain_AndPlaylistsFollow()
    {
        var track = Song(Path.Combine(_library, "ヨルシカ", "盗作", "a.flac"), "花に亡霊", "ヨルシカ", "盗作", 14);
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".lrc"), "[00:01.00]a");
        var first = Analyze(track);
        await DeviceSync.SendAsync(first, first.Songs, null, null, CancellationToken.None);
        string oldCopy = Path.Combine(_device, "Japan", "ヨルシカ", "盗作", "a.flac");
        var created = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(oldCopy, created);
        File.WriteAllText(Path.Combine(_device, "Mix.m3u"), "#EXTM3U\r\nJapan/ヨルシカ/盗作/a.flac\r\n");

        var (renamed, moves) = RenameOnPc(track, Path.Combine(_library, "ヨルシカ (Yorushika)", "盗作", "14 花に亡霊.flac"));
        var state = Analyze(moves, renamed);
        var song = Assert.Single(state.Songs);
        Assert.Equal((DeviceSongStatus.NeedsUpdate, true, oldCopy), (song.Status, song.Moved, song.DevicePath));

        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        string newCopy = Path.Combine(_device, "Japan", "ヨルシカ (Yorushika)", "盗作", "14 花に亡霊.flac");
        Assert.Equal((1, 0), (result.Moved, result.Copied));
        Assert.Equal(created, File.GetCreationTimeUtc(newCopy)); // dipindah, bukan disalin ulang
        Assert.True(File.Exists(Path.ChangeExtension(newCopy, ".lrc")));
        Assert.False(Directory.Exists(Path.Combine(_device, "Japan", "ヨルシカ")));
        Assert.Contains("Japan/ヨルシカ (Yorushika)/盗作/14 花に亡霊.flac", File.ReadAllText(Path.Combine(_device, "Mix.m3u")));
        Assert.Equal(DeviceSongStatus.Synced, Assert.Single(Analyze(moves, renamed).Songs).Status);
        Assert.Equal(DeviceSongStatus.Synced, Assert.Single(Analyze(renamed).Songs).Status); // juga tanpa riwayat pindah
    }

    [Fact]
    public async Task SongRenamedAndEditedOnThePc_IsCopiedToItsNewPlace_AndTheOldCopyIsRemoved()
    {
        var track = Song(Path.Combine(_library, "A", "X", "a.flac"), "Old Title", "A", "X", 1);
        var first = Analyze(track);
        await DeviceSync.SendAsync(first, first.Songs, null, null, CancellationToken.None);
        string oldCopy = Path.Combine(_device, "Japan", "A", "X", "a.flac");

        var (renamed, moves) = RenameOnPc(track, Path.Combine(_library, "A", "X", "01 New Title.flac"));
        Tag(renamed.FilePath, "Old Title", "A", "X", 2); // nomor track-nya diedit: lagunya berubah, tapi tetap lagu yang sama
        File.SetLastWriteTimeUtc(renamed.FilePath, DateTime.UtcNow.AddMinutes(1));
        renamed =TagReader.Read(renamed.FilePath, FileStamp.From(new FileInfo(renamed.FilePath)), out _);

        var state = Analyze(moves, renamed);
        var song = Assert.Single(state.Songs);
        Assert.Equal((DeviceSongStatus.NeedsUpdate, false), (song.Status, song.Moved));

        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.Equal((1, 1), (result.Copied, result.Removed));
        Assert.False(File.Exists(oldCopy));
        Assert.True(File.Exists(Path.Combine(_device, "Japan", "A", "X", "01 New Title.flac")));
        Assert.Empty(Analyze(moves, renamed).DeviceOnly);
    }

    [Fact]
    public async Task SongRenamedOnThePc_WhoseNewPlaceIsTakenOnTheDevice_IsLeftWhereItIs()
    {
        var track = Song(Path.Combine(_library, "A", "X", "a.flac"), "a", "A", "X", 1);
        var first = Analyze(track);
        await DeviceSync.SendAsync(first, first.Songs, null, null, CancellationToken.None);
        string oldCopy = Path.Combine(_device, "Japan", "A", "X", "a.flac");
        string taken = Path.Combine(_device, "Japan", "A", "X", "01 a.flac");
        File.WriteAllText(taken, "the user's own file");

        var (renamed, moves) = RenameOnPc(track, Path.Combine(_library, "A", "X", "01 a.flac"));
        var state = Analyze(moves, renamed);
        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.Equal((0, 0), (result.Moved, result.Copied));
        Assert.Equal([taken], result.Skipped);
        Assert.True(File.Exists(oldCopy));
        Assert.Equal("the user's own file", File.ReadAllText(taken));
        Assert.Equal(DeviceSongStatus.NeedsUpdate, Assert.Single(Analyze(moves, renamed).Songs).Status);
    }

    [Fact]
    public async Task NewFileAtTheOldPcPath_KeepsTheOldCopy()
    {
        // Path lama dipakai lagi oleh file lain: salinan lama milik file itu, bukan lagu yang dipindah
        var track = Song(Path.Combine(_library, "A", "X", "a.flac"), "a", "A", "X", 1);
        var first = Analyze(track);
        await DeviceSync.SendAsync(first, first.Songs, null, null, CancellationToken.None);

        var (renamed, moves) = RenameOnPc(track, Path.Combine(_library, "A", "X", "01 a.flac"));
        var replacement = Song(track.FilePath, "a", "A", "X", 1);

        var state = Analyze(moves, renamed, replacement);

        Assert.Equal(DeviceSongStatus.Synced, state.Songs.Single(s => s.Track.FilePath == replacement.FilePath).Status);
        Assert.Equal(DeviceSongStatus.PcOnly, state.Songs.Single(s => s.Track.FilePath == renamed.FilePath).Status);
    }

    [Fact]
    public async Task SongRenamedOnThePc_WithAnotherTitle_NeverDeletesTheOldCopy()
    {
        // Riwayat pindah hanya mencatat path: salinan lama yang tag-nya bukan lagu ini lagi tidak dihapus
        var track = Song(Path.Combine(_library, "A", "X", "a.flac"), "Old Title", "A", "X", 1);
        var first = Analyze(track);
        await DeviceSync.SendAsync(first, first.Songs, null, null, CancellationToken.None);
        string oldCopy = Path.Combine(_device, "Japan", "A", "X", "a.flac");

        var (renamed, moves) = RenameOnPc(track, Path.Combine(_library, "A", "X", "01 New Title.flac"));
        Tag(renamed.FilePath, "New Title", "A", "X", 1);
        File.SetLastWriteTimeUtc(renamed.FilePath, DateTime.UtcNow.AddMinutes(1));
        renamed = TagReader.Read(renamed.FilePath, FileStamp.From(new FileInfo(renamed.FilePath)), out _);

        var state = Analyze(moves, renamed);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.True(File.Exists(oldCopy));
        Assert.True(File.Exists(Path.Combine(_device, "Japan", "A", "X", "01 New Title.flac")));
    }

    [Fact]
    public async Task PathUsedAgainByAnotherSong_NeverDeletesTheFirstSongsCopy()
    {
        string b = Path.Combine(_library, "A", "X", "01 One.flac");
        var one = Song(b, "One", "A", "X", 1);
        var first = Analyze(one);
        await DeviceSync.SendAsync(first, first.Songs, null, null, CancellationToken.None);
        string copyOfOne = Path.Combine(_device, "Japan", "A", "X", "01 One.flac");

        // "One" dipindah (b → c) lalu dihapus dari PC; lagu lain kemudian ada di b dan dipindah b → e
        string c = Path.Combine(_library, "A", "X", "02 One.flac"), e = Path.Combine(_library, "B", "Y", "05 Two.flac");
        File.Move(b, c);
        File.Delete(c);
        Song(b, "Two", "B", "Y", 5);
        File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddHours(1));
        Directory.CreateDirectory(Path.GetDirectoryName(e)!);
        File.Move(b, e);
        var moves = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [b] = e }; // seperti di database: b → c diganti b → e
        var two = TagReader.Read(e, FileStamp.From(new FileInfo(e)), out _);

        var state = Analyze(moves, two);
        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.True(File.Exists(copyOfOne));
        Assert.Equal(0, result.Removed);
    }

    [Fact]
    public async Task ImportedSong_OrganizedOnThePc_StaysWhereTheUserPutIt()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        string niki = Path.Combine(_device, "NIKI", "BUZZ", "01 Afraid.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(niki)!);
        File.Copy(track.FilePath, niki);
        Tag(niki, "Afraid", "NIKI", "BUZZ", 1);
        string english = Path.Combine(_root, "music", "English");
        var state = Analyze(track);
        await DeviceSync.ImportAsync(state, DeviceSync.PlanImport(state.DeviceOnly, _device, [_library], english), null, CancellationToken.None);
        string imported = Path.Combine(english, "NIKI", "BUZZ", "01 Afraid.flac");

        string organized = Path.Combine(english, "NIKI", "BUZZ (2020)", "01 Afraid.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(organized)!);
        File.Move(imported, organized);
        var moves = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [imported] = organized };
        var importedTrack = TagReader.Read(organized, FileStamp.From(new FileInfo(organized)), out _);

        var manifest = DeviceManifest.Load(_device);
        DeviceCopy.RefreshIndex(_device, manifest);
        var after = DeviceSync.Analyze([track, importedTrack], [_library, english], _device, manifest, moves);
        var song = after.Songs.Single(s => s.Track.FilePath == organized);
        await DeviceSync.SendAsync(after, [song], null, null, CancellationToken.None);

        Assert.Equal((DeviceSongStatus.Synced, niki), (song.Status, song.DevicePath));
        Assert.True(File.Exists(niki));
    }

    [Fact]
    public async Task TwoSongsThatSwapNamesOnThePc_AreMovedOnTheDevice_WithoutCopyingAgain()
    {
        string dbFolder = Path.Combine(_root, "db");
        var db = new LibraryDatabase(Path.Combine(dbFolder, "library.db"));
        try
        {
            db.AddFolder(_library);
            var a = Song(Path.Combine(_library, "A", "X", "a.flac"), "Alpha", "A", "X", 1);
            var b = Song(Path.Combine(_library, "A", "X", "b.flac"), "Beta", "A", "X", 2);
            File.SetLastWriteTimeUtc(b.FilePath, DateTime.UtcNow.AddHours(-3));
            b = TagReader.Read(b.FilePath, FileStamp.From(new FileInfo(b.FilePath)), out _);
            var first = Analyze(a, b);
            await DeviceSync.SendAsync(first, first.Songs, null, null, CancellationToken.None);

            // Alpha mengambil nama lama Beta, Beta pindah ke nama baru
            string c = Path.Combine(_library, "A", "X", "c.flac");
            LibraryOrganizer.Apply([new OrganizeMove(a.FilePath, b.FilePath, "A"), new OrganizeMove(b.FilePath, c, "A")],
                db.GetFolders(), db, Path.Combine(dbFolder, "journal.json"), null, CancellationToken.None);
            var alpha = TagReader.Read(b.FilePath, FileStamp.From(new FileInfo(b.FilePath)), out _);
            var beta = TagReader.Read(c, FileStamp.From(new FileInfo(c)), out _);
            var moves = db.GetPathMoves();

            var state = Analyze(moves, alpha, beta);
            Assert.All(state.Songs, s => Assert.True(s.Moved));
            var result = await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

            Assert.Equal((2, 0, 0), (result.Moved, result.Copied, result.Removed));
            string Title(string relative) =>
                TagReader.Read(Path.Combine(_device, relative), FileStamp.From(new FileInfo(Path.Combine(_device, relative))), out _).Title!;
            Assert.Equal("Alpha", Title(Path.Combine("Japan", "A", "X", "b.flac")));
            Assert.Equal("Beta", Title(Path.Combine("Japan", "A", "X", "c.flac")));
            Assert.False(File.Exists(Path.Combine(_device, "Japan", "A", "X", "a.flac")));
            var again = Analyze(moves, alpha, beta);
            Assert.All(again.Songs, s => Assert.Equal(DeviceSongStatus.Synced, s.Status));
            Assert.Empty(again.DeviceOnly);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
    }

    [Fact]
    public async Task NewRipOfTheSameSongAtTheOldPath_ReplacesItsCopyInPlace()
    {
        var track = Song(Path.Combine(_library, "A", "X", "a.flac"), "a", "A", "X", 1);
        var first = Analyze(track);
        await DeviceSync.SendAsync(first, first.Songs, null, null, CancellationToken.None);
        var (_, moves) = RenameOnPc(track, Path.Combine(_library, "A", "X", "01 a.flac"));
        File.Delete(Path.Combine(_library, "A", "X", "01 a.flac"));

        // Lagu yang sama ditaruh lagi di path lamanya, di luar aplikasi
        var again = Song(track.FilePath, "a", "A", "X", 1);
        File.SetLastWriteTimeUtc(again.FilePath, DateTime.UtcNow.AddHours(1));
        again = TagReader.Read(again.FilePath, FileStamp.From(new FileInfo(again.FilePath)), out _);

        var song = Assert.Single(Analyze(moves, again).Songs);

        Assert.Equal(DeviceSongStatus.NeedsUpdate, song.Status);
        Assert.Equal(Path.Combine(_device, "Japan", "A", "X", "a.flac"), song.DevicePath);
    }

    [Fact]
    public async Task SendingAPlaylist_AfterARename_DoesNotCopyTheSongAgain()
    {
        var track = Song(Path.Combine(_library, "A", "X", "a.flac"), "a", "A", "X", 1);
        var first = Analyze(track);
        await DeviceSync.SendAsync(first, first.Songs, null, null, CancellationToken.None);
        var (renamed, moves) = RenameOnPc(track, Path.Combine(_library, "A", "X", "01 a.flac"));

        var manifest = DeviceManifest.Load(_device);
        DeviceCopy.RefreshIndex(_device, manifest);
        var plan = DeviceCopy.Plan([renamed], [_library], _device, manifest, moves);

        Assert.Empty(plan.ToCopy);
        Assert.Equal(Path.Combine(_device, "Japan", "A", "X", "a.flac"), Assert.Single(plan.Playlist).DevicePath);
    }

    /// <summary>Lagu dipindah di PC seperti oleh Organize Files: file dan .lrc-nya, dengan riwayat pindahnya.</summary>
    private static (Track Track, IReadOnlyDictionary<string, string> Moves) RenameOnPc(Track track, string newPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
        File.Move(track.FilePath, newPath);
        string lyrics = Path.ChangeExtension(track.FilePath, ".lrc");
        if (File.Exists(lyrics))
            File.Move(lyrics, Path.ChangeExtension(newPath, ".lrc"));
        var moves = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [track.FilePath] = newPath };
        return (TagReader.Read(newPath, FileStamp.From(new FileInfo(newPath)), out _), moves);
    }

    private DeviceSyncState Analyze(IReadOnlyDictionary<string, string> moves, params Track[] tracks)
    {
        var manifest = DeviceManifest.Load(_device);
        DeviceCopy.RefreshIndex(_device, manifest);
        return DeviceSync.Analyze(tracks, [_library], _device, manifest, moves);
    }

    private DeviceSyncState Analyze(params Track[] tracks)
    {
        var manifest = DeviceManifest.Load(_device);
        DeviceCopy.RefreshIndex(_device, manifest);
        return DeviceSync.Analyze(tracks, [_library], _device, manifest);
    }

    private static Track Song(string path, string title, string artist, string album, int number)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.flac"), path);
        Tag(path, title, artist, album, number);
        return TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
    }

    /// <summary>WAV mono 8 kHz 8-bit berisi hening sepanjang <paramref name="seconds"/> detik.</summary>
    private static byte[] Wav(int seconds)
    {
        int data = 8000 * seconds;
        var bytes = new byte[44 + data];
        "RIFF"u8.CopyTo(bytes.AsSpan(0));
        BitConverter.TryWriteBytes(bytes.AsSpan(4), 36 + data);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BitConverter.TryWriteBytes(bytes.AsSpan(16), 16);
        BitConverter.TryWriteBytes(bytes.AsSpan(20), (short)1);
        BitConverter.TryWriteBytes(bytes.AsSpan(22), (short)1);
        BitConverter.TryWriteBytes(bytes.AsSpan(24), 8000);
        BitConverter.TryWriteBytes(bytes.AsSpan(28), 8000);
        BitConverter.TryWriteBytes(bytes.AsSpan(32), (short)1);
        BitConverter.TryWriteBytes(bytes.AsSpan(34), (short)8);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BitConverter.TryWriteBytes(bytes.AsSpan(40), data);
        bytes.AsSpan(44).Fill(0x80);
        return bytes;
    }

    private static void Tag(string path, string title, string artist, string album, int number)
    {
        using var file = TagLib.File.Create(path);
        file.Tag.Title = title;
        file.Tag.Performers = [artist];
        file.Tag.Album = album;
        file.Tag.Track = (uint)number;
        file.Save();
    }
}
