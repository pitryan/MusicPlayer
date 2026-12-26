namespace MusicPlayer.Library.Tests;

/// <summary>Lirik dari LRCLIB disimpan sebagai .lrc di sebelah lagunya (lihat LyricsFinder.SaveAsLrcFile).</summary>
public sealed class LyricsFileSaveTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MusicPlayer.Library.Tests", Guid.NewGuid().ToString("N"));

    public LyricsFileSaveTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void SyncedLyrics_AreSavedNextToTheSong_AndReadBackAsTheSameLines()
    {
        var track = Song("01 勇者.flac");
        var lyrics = LrcParser.Parse("[00:01.00]一行目\n[00:05.50]二行目")!;

        string? path = LyricsFinder.SaveAsLrcFile(track, lyrics);

        Assert.Equal(Path.Combine(_folder, "01 勇者.lrc"), path);
        var found = new LyricsFinder(null, null).FindLocal(track);
        Assert.Equal(LyricsSource.LrcFile, found!.Source);
        Assert.Equal(lyrics.Lines, found.Lyrics.Lines);
        Assert.False(File.ReadAllBytes(path!).AsSpan().StartsWith("﻿"u8)); // UTF-8 tanpa BOM
    }

    [Fact]
    public void ExistingLrcFile_IsNeverReplaced()
    {
        var track = Song("01 勇者.flac");
        string existing = Path.Combine(_folder, "01 勇者.lrc");
        File.WriteAllText(existing, "[00:01.00]my own timing");

        Assert.Null(LyricsFinder.SaveAsLrcFile(track, LrcParser.Parse("[00:02.00]downloaded")!));
        Assert.Equal("[00:01.00]my own timing", File.ReadAllText(existing));
    }

    private const string Timed = "[00:02.00]alpha\n[00:03.25]beta";
    private static readonly string Key = LyricsCache.KeyFor("Title", "Artist", "Record", 123);

    private (Track Track, LyricsCache Cache, LyricsFinder Finder) WithCache()
    {
        var track = Song("test.flac") with
        {
            Title = " Title ", AlbumArtist = "Artist", Album = "Record - Single", Duration = TimeSpan.FromSeconds(123.2)
        };
        var cache = new LyricsCache(Path.Combine(_folder, "cache"));
        cache.Put(Key, new CachedLyrics(OnlineStatus.Found, Timed, null, DateTime.UtcNow));
        return (track, cache, new LyricsFinder(cache, null));
    }

    [Fact]
    public void VerifiedSidecarReplacesMatchingCacheAndWorksOffline()
    {
        var (track, cache, finder) = WithCache();
        Assert.NotNull(cache.Get(Key, DateTime.UtcNow));
        finder.SaveDownloaded(track, LrcParser.Parse(Timed)!);
        var found = finder.FindLocal(track);
        Assert.Equal(LyricsSource.LrcFile, found!.Source);
        Assert.Equal(Timed, LrcWriter.Format(found.Lyrics));
        Assert.Null(cache.Get(Key, DateTime.UtcNow));
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "cache")));
    }

    [Fact]
    public void OlderDuplicateIsPrunedOnReadOnlyWhenEnabled()
    {
        var (track, cache, finder) = WithCache();
        string path = Path.ChangeExtension(track.FilePath, ".lrc");
        File.WriteAllText(path, Timed);
        finder.FindLocal(track, pruneDuplicates: false);
        Assert.NotNull(cache.Get(Key, DateTime.UtcNow));
        finder.FindLocal(track, pruneDuplicates: true);
        Assert.Null(cache.Get(Key, DateTime.UtcNow));
        Assert.Equal(Timed, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain")]
    [InlineData("[00:02.001]alpha\n[00:03.25]beta")]
    [InlineData("[00:02.01]alpha\n[00:03.25]beta")]
    [InlineData("[00:02.00]different")]
    public void ExistingUnrelatedSidecarAndFallbackAreBothPreserved(string text)
    {
        var (track, cache, finder) = WithCache();
        string path = Path.ChangeExtension(track.FilePath, ".lrc");
        File.WriteAllText(path, text);
        finder.SaveDownloaded(track, LrcParser.Parse(Timed)!);
        finder.FindLocal(track, pruneDuplicates: true);
        Assert.Equal(text, File.ReadAllText(path));
        Assert.NotNull(cache.Get(Key, DateTime.UtcNow));
    }

    [Fact]
    public void FailedMoveLeavesNoTemporaryFilesAndKeepsCache()
    {
        var (track, cache, finder) = WithCache();
        Directory.CreateDirectory(Path.ChangeExtension(track.FilePath, ".lrc"));
        finder.SaveDownloaded(track, LrcParser.Parse(Timed)!);
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
        Assert.NotNull(cache.Get(Key, DateTime.UtcNow));
    }

    [Fact]
    public void PlainLyricsDoNotCreateAnUntimedSidecar()
    {
        var (track, cache, finder) = WithCache();
        cache.Put(Key, new CachedLyrics(OnlineStatus.Found, null, "plain", DateTime.UtcNow));
        finder.SaveDownloaded(track, LrcParser.Parse("plain")!);
        Assert.False(File.Exists(Path.ChangeExtension(track.FilePath, ".lrc")));
        Assert.Equal("plain", cache.Get(Key, DateTime.UtcNow)?.PlainLyrics);
    }

    [Fact]
    public void OldSaveDoesNotEvictNewerSearchResult()
    {
        var (track, cache, finder) = WithCache();
        cache.Put(Key, new CachedLyrics(OnlineStatus.Found, "[00:03]new", null, DateTime.UtcNow));
        finder.SaveDownloaded(track, LrcParser.Parse(Timed)!);
        Assert.Equal("[00:03]new", cache.Get(Key, DateTime.UtcNow)?.SyncedLyrics);
        Assert.False(File.Exists(Path.ChangeExtension(track.FilePath, ".lrc")));
    }

    [Fact]
    public void PreservesMillisecondsAndLayersBeforeDiscardingCache()
    {
        var (track, cache, finder) = WithCache();
        const string original = "[ar:test]\n[00:03.123]one\n[00:03.123]reading\n[00:03.123]translation";
        cache.Put(Key, new CachedLyrics(OnlineStatus.Found, original, null, DateTime.UtcNow));
        finder.SaveDownloaded(track, LrcParser.Parse(original)!);
        Assert.Equal(original, File.ReadAllText(Path.ChangeExtension(track.FilePath, ".lrc")).TrimEnd());
        Assert.Null(cache.Get(Key, DateTime.UtcNow));
        var line = Assert.Single(finder.FindLocal(track)!.Lyrics.Lines);
        Assert.Equal(3123, line.Time.TotalMilliseconds);
        Assert.Equal("translation", line.Translation);
    }

    [Theory]
    [InlineData(OnlineStatus.Instrumental)]
    [InlineData(OnlineStatus.NotFound)]
    public void StatusOnlyCacheIsPreserved(OnlineStatus status)
    {
        var (track, cache, finder) = WithCache();
        var now = DateTime.UtcNow;
        cache.Put(Key, new CachedLyrics(status, null, null, now));
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".lrc"), Timed);
        finder.FindLocal(track, pruneDuplicates: true);
        Assert.Equal(status, cache.Get(Key, now)?.Status);
        if (status == OnlineStatus.NotFound)
            Assert.Null(cache.Get(Key, now.AddDays(8)));
    }

    private Track Song(string name)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, []);
        return new Track { FilePath = path, FolderPath = _folder };
    }
}
