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
}
