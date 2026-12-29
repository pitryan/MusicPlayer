namespace MusicPlayer.Library.Tests;

public sealed class ArtworkCacheTests
{
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference BindTemporaryView(ArtworkCache<string> cache)
    {
        var owner = new List<string?>();
        _ = cache.BindAsync(owner, "song", 96, owner.Add);
        return new WeakReference(owner);
    }

    [Fact]
    public void CallbackCannotKeepDiscardedOwnerAlive()
    {
        var cache = new ArtworkCache<string>((_, _) => Task.FromResult<string?>("cover"));
        var owner = BindTemporaryView(cache);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(owner.IsAlive);
        cache.Invalidate(["song"]);
        Assert.Null(cache.TryGetAny("song"));
    }

    [Fact]
    public async Task EditReplacesAllSizesAndLeavesOtherTracksAlone()
    {
        string version = "before";
        int loads = 0;
        var cache = new ArtworkCache<string>((path, width) =>
        {
            loads++;
            return Task.FromResult<string?>($"{version}/{width}");
        });
        object owner = new();
        string? small = null, large = null, other = null;
        await cache.BindAsync(owner, "song", 96, value => small = value);
        await cache.BindAsync(owner, "Song", 360, value => large = value, 1);
        await cache.BindAsync(owner, "second", 96, value => other = value, 2);
        Assert.Equal("before/360", cache.TryGetAny("song"));
        version = "after";
        cache.Invalidate(["SONG", "song"]);
        Assert.Equal("after/96", small);
        Assert.Equal("after/360", large);
        Assert.Equal("before/96", other);
        Assert.Equal(5, loads);
        GC.KeepAlive(owner);
    }

    [Fact]
    public async Task LateOldReadCannotOverwriteNewImageOrReturnItToCache()
    {
        var old = new TaskCompletionSource<string?>();
        int reads = 0;
        var cache = new ArtworkCache<string>((_, _) => ++reads == 1 ? old.Task : Task.FromResult<string?>("new"));
        object owner = new();
        var shown = new List<string?>();
        Task first = cache.BindAsync(owner, "song", 96, shown.Add);
        Task second = cache.BindAsync(owner, "song", 96, shown.Add, 1);
        Assert.Equal(1, reads);
        cache.Invalidate(["song"]);
        old.SetResult("old");
        await Task.WhenAll(first, second);
        Assert.Equal(2, reads);
        Assert.DoesNotContain("old", shown);
        Assert.Equal("new", shown.Last());
        Assert.Equal("new", cache.TryGetAny("song"));
        GC.KeepAlive(owner);
    }

    [Fact]
    public async Task ReboundOwnerDoesNotReceivePreviousTrack()
    {
        var old = new TaskCompletionSource<string?>();
        var cache = new ArtworkCache<string>((path, _) => path == "first" ? old.Task : Task.FromResult<string?>("second"));
        object owner = new();
        string? shown = null;
        Task first = cache.BindAsync(owner, "first", 96, image => shown = image);
        await cache.BindAsync(owner, "second", 96, image => shown = image);
        old.SetResult("first");
        await first;
        cache.Invalidate(["first"]);
        Assert.Equal("second", shown);
        cache.Unbind(owner);
        cache.Invalidate(["second"]);
        Assert.Null(cache.TryGetAny("second"));
        GC.KeepAlive(owner);
    }

    [Fact]
    public async Task DeletedCoverClearsTheOldImageBeforeTheNewReadCompletes()
    {
        var pending = new TaskCompletionSource<string?>();
        bool removed = false;
        var cache = new ArtworkCache<string>((_, _) => removed ? pending.Task : Task.FromResult<string?>("first"));
        object owner = new();
        string? shown = null;
        await cache.BindAsync(owner, "song", 96, v => shown = v);
        removed = true;
        cache.Invalidate(["song"]);
        Assert.Null(shown);
        Assert.Null(cache.TryGetAny("song"));
        pending.SetResult(null);
        await cache.BindAsync(owner, "song", 96, v => shown = v);
        Assert.Null(shown);
    }

    [Fact]
    public async Task RecentlyViewedSizeSurvivesEntryLimitIncludingMissingArt()
    {
        int loads = 0;
        var cache = new ArtworkCache<string>((path, width) =>
        {
            loads++;
            return Task.FromResult<string?>(path == "missing" ? null : $"{path}/{width}");
        }, maxEntries: 2);
        var owner = new object();
        await cache.BindAsync(owner, "album", 80, _ => { });
        await cache.BindAsync(owner, "album", 360, _ => { });
        await cache.BindAsync(owner, "ALBUM", 80, _ => { });
        await cache.BindAsync(owner, "missing", 96, _ => { });
        await cache.BindAsync(owner, "missing", 96, _ => { });
        Assert.Equal(3, loads);
        Assert.Equal("album/80", cache.TryGetAny("album"));
        await cache.BindAsync(owner, "other", 80, _ => { });
        Assert.Equal("album/80", cache.TryGetAny("album"));
        await cache.BindAsync(owner, "missing", 96, _ => { });
        Assert.Equal(5, loads);
    }

    [Fact]
    public async Task PixelBudgetEvictsOldSizesButOversizedCoverStillDisplays()
    {
        var cache = new ArtworkCache<string>((path, width) =>
            Task.FromResult<string?>($"{path}/{width}"), maxBytes: 4 * (8 * 8 + 6 * 6));
        object owner = new();
        await cache.BindAsync(owner, "one", 8, _ => { });
        await cache.BindAsync(owner, "two", 6, _ => { });
        Assert.Equal("one/8", cache.TryGetAny("one"));
        await cache.BindAsync(owner, "three", 6, _ => { });
        Assert.Null(cache.TryGetAny("two"));
        Assert.Equal("one/8", cache.TryGetAny("one"));
        string? large = null;
        await cache.BindAsync(owner, "large", 11, value => large = value);
        Assert.Equal("large/11", large);
        Assert.Null(cache.TryGetAny("large"));
        Assert.Equal("one/8", cache.TryGetAny("one"));
        Assert.Equal("three/6", cache.TryGetAny("three"));
    }

    [Fact]
    public async Task BudgetUsesAspectRatioAtDecodeWidthAndKeepsRecentlyViewedImages()
    {
        // Dua gambar lanskap muat tepat di batas. Perkiraan dari lebar yang diminta saja terlalu besar.
        var cache = new ArtworkCache<string>((path, _) =>
            Task.FromResult(new ArtworkLoad<string>(path, 800, 300, 24)), maxBytes: 240);
        object owner = new();
        await cache.BindAsync(owner, "a", 8, _ => { });
        await cache.BindAsync(owner, "b", 8, _ => { });
        Assert.Equal("a", cache.TryGetAny("a"));
        Assert.Equal("b", cache.TryGetAny("b"));
        await cache.BindAsync(owner, "a", 8, _ => { });
        await cache.BindAsync(owner, "c", 8, _ => { });
        Assert.Null(cache.TryGetAny("b"));
        Assert.Equal("a", cache.TryGetAny("a"));
        Assert.Equal("c", cache.TryGetAny("c"));
    }

    [Fact]
    public async Task FractionalHeightRoundsUpAndMissingArtworkUsesOnlyOneSlot()
    {
        // Lebar 2 dengan rasio 3:2 menghasilkan tinggi 1,33 piksel, dibulatkan menjadi 2.
        int missingReads = 0;
        var cache = new ArtworkCache<string>((path, _) =>
        {
            if (path == "missing")
            {
                missingReads++;
                return Task.FromResult(new ArtworkLoad<string>(null, 30, 20, 128));
            }
            return Task.FromResult(new ArtworkLoad<string>(path, 30, 20, 0));
        }, maxEntries: 2, maxBytes: 31);
        object owner = new();
        await cache.BindAsync(owner, "first", 2, _ => { });
        await cache.BindAsync(owner, "second", 2, _ => { });
        Assert.Null(cache.TryGetAny("first"));
        await cache.BindAsync(owner, "missing", 2, _ => { });
        await cache.BindAsync(owner, "missing", 2, _ => { });
        Assert.Equal(1, missingReads);
        Assert.Equal("second", cache.TryGetAny("second"));
    }

    [Fact]
    public async Task EncodedSourceCanEvictEvenWhenAllDecodedPixelsFit()
    {
        var cache = new ArtworkCache<string>((path, _) =>
            Task.FromResult(new ArtworkLoad<string>(path, 3, 5, path == "large" ? 61 : 0)), maxBytes: 180);
        object owner = new();
        await cache.BindAsync(owner, "a", 3, _ => { });
        await cache.BindAsync(owner, "b", 3, _ => { });
        await cache.BindAsync(owner, "large", 3, _ => { });
        Assert.Null(cache.TryGetAny("a"));
        Assert.Null(cache.TryGetAny("b"));
        Assert.Equal("large", cache.TryGetAny("large"));
        cache.Unbind(owner);
        cache.Invalidate(["large"]);
        await cache.BindAsync(owner, "a", 3, _ => { });
        await cache.BindAsync(owner, "b", 3, _ => { });
        await cache.BindAsync(owner, "c", 3, _ => { });
        Assert.Equal("a", cache.TryGetAny("a"));
    }

    [Theory]
    [InlineData(0, 0, 1L)]
    [InlineData(4, 4, 1L)]
    [InlineData(1, int.MaxValue, 0L)]
    [InlineData(1, 1, long.MaxValue)]
    public async Task OversizedResultStillDisplaysAndDoesNotDisplaceCachedImage(int width, int height, long encoded)
    {
        var cache = new ArtworkCache<string>((path, _) => Task.FromResult(path == "huge"
            ? new ArtworkLoad<string>(path, width, height, encoded)
            : new ArtworkLoad<string>(path, 4, 4, 0)), maxBytes: 64);
        object owner = new();
        await cache.BindAsync(owner, "small", 4, _ => { });
        string? displayed = null;
        await cache.BindAsync(owner, "huge", 4, image => displayed = image);
        Assert.Equal("huge", displayed);
        Assert.Null(cache.TryGetAny("huge"));
        Assert.Equal("small", cache.TryGetAny("small"));
    }

    [Fact]
    public async Task PendingReadIsSharedEvenUnderPressureAndEvictedSubscribersStillRefresh()
    {
        var pending = new TaskCompletionSource<string?>();
        int reads = 0;
        var cache = new ArtworkCache<string>((path, _) =>
            path == "slow" && ++reads == 1 ? pending.Task : Task.FromResult<string?>("updated"), maxEntries: 1);
        string? first = null, second = null;
        object owner = new();
        Task load1 = cache.BindAsync(owner, "slow", 360, value => first = value, 1);
        await cache.BindAsync(owner, "fast", 96, _ => { });
        Task load2 = cache.BindAsync(owner, "slow", 360, value => second = value, 2);
        Assert.Equal(1, reads);
        pending.SetResult("original");
        await Task.WhenAll(load1, load2);
        await cache.BindAsync(owner, "other", 96, _ => { });
        Assert.Null(cache.TryGetAny("slow"));
        Assert.Equal("original", first);
        Assert.Equal("original", second);
        cache.Invalidate(["SLOW"]);
        Assert.Equal("updated", first);
        Assert.Equal("updated", second);
        Assert.Equal(2, reads);
        GC.KeepAlive(owner);
    }

    [Fact]
    public async Task FailedLoadDoesNotPoisonNextRead()
    {
        int reads = 0;
        var cache = new ArtworkCache<string>((_, _) => ++reads == 1
            ? Task.FromException<string?>(new IOException()) : Task.FromResult<string?>("retry"));
        object owner = new();
        await Assert.ThrowsAsync<IOException>(() => cache.BindAsync(owner, "song", 96, _ => { }));
        await cache.BindAsync(owner, "song", 96, _ => { });
        Assert.Equal("retry", cache.TryGetAny("song"));
    }

    [Fact]
    public void ThumbnailReloadsAfterEvictionWithoutPinningTheBitmap()
    {
        int reads = 0;
        var cache = new ArtworkCache<object>((_, _) =>
        {
            ++reads;
            return Task.FromResult<object?>(new object());
        }, maxEntries: 1);
        var thumbnail = new ArtworkThumbnail<object>(cache, "first", 360, () => { });
        var weak = LoadThenEvict(cache, thumbnail);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.IsAlive);
        Assert.NotNull(thumbnail.Get());
        Assert.Equal(3, reads);
        GC.KeepAlive(thumbnail);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference LoadThenEvict(ArtworkCache<object> cache, ArtworkThumbnail<object> thumbnail)
    {
        var image = thumbnail.Get();
        Assert.NotNull(image);
        _ = cache.BindAsync(new object(), "second", 360, _ => { });
        Assert.Same(image, thumbnail.Get());
        return new WeakReference(image);
    }

    [Fact]
    public void MissingThumbnailWaitsForAnEditInsteadOfReloadingOnEveryBinding()
    {
        int reads = 0;
        var cache = new ArtworkCache<string>((_, _) => Task.FromResult(++reads == 1 ? null : "new"));
        var thumbnail = new ArtworkThumbnail<string>(cache, "song", 80, () => { });
        Assert.Null(thumbnail.Get());
        Assert.Null(thumbnail.Get());
        Assert.Equal(1, reads);
        cache.Invalidate(["song"]);
        Assert.Equal("new", thumbnail.Get());
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task LateReadCannotReviveEditedArtworkAfterEviction()
    {
        var old = new TaskCompletionSource<string?>();
        int reads = 0;
        var cache = new ArtworkCache<string>((path, _) =>
            path == "album" && ++reads == 1 ? old.Task : Task.FromResult<string?>(path + "-new"), maxEntries: 1);
        var thumbnail = new ArtworkThumbnail<string>(cache, "album", 360, () => { });
        Assert.Null(thumbnail.Get());
        var owner = new object();
        var updates = new List<string?>();
        Task pending = cache.BindAsync(owner, "album", 360, updates.Add);
        cache.Invalidate(["ALBUM"]);
        Assert.Equal("album-new", thumbnail.Get());
        await cache.BindAsync(owner, "other", 360, _ => { }, slot: 1);
        Assert.Null(cache.TryGetAny("album"));

        old.SetResult("old");
        await pending;
        Assert.DoesNotContain("old", updates);
        Assert.Equal("album-new", thumbnail.Get());
        Assert.Equal("other-new", cache.TryGetAny("other"));
        Assert.Equal(2, reads);
        GC.KeepAlive(updates);
        GC.KeepAlive(owner);
    }

    [Fact]
    public void RedisplayingThumbnailPromotesItWithoutAnotherRead()
    {
        int reads = 0;
        var cache = new ArtworkCache<string>((path, _) =>
        {
            ++reads;
            return Task.FromResult<string?>(path);
        }, maxEntries: 2);
        var first = new ArtworkThumbnail<string>(cache, "first", 96, () => { });
        Assert.Equal("first", first.Get());
        Assert.Equal("second", new ArtworkThumbnail<string>(cache, "second", 96, () => { }).Get());
        Assert.Equal("first", first.Get());
        Assert.Equal("third", new ArtworkThumbnail<string>(cache, "third", 96, () => { }).Get());
        Assert.Null(cache.TryGetAny("second"));
        Assert.Equal("first", cache.TryGetAny("first"));
        Assert.Equal(3, reads);
    }
}
