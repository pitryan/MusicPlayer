using System.Runtime.CompilerServices;
using MusicPlayer.Library;

/// <summary>
/// Uji masa hidup objek cache di proses terpisah. Gambar diwakili penanda kecil sehingga hasil
/// menunjukkan jumlah objek yang bertahan, bukan konsumsi memori gambar WinUI atau GPU.
/// </summary>
internal static class ArtworkProfile
{
    private const int Albums = 411;
    private const int Rounds = 30;
    private const int Width = 360;
    private const int Retained = 64 * 1024 * 1024 / (Width * Width * 4);

    private sealed class Tile
    {
        public object? Cover { get; private set; }
        public void Display(object? cover) => Cover = cover;
    }

    public static int Run()
    {
        string[] paths = Enumerable.Range(1, Albums).Select(i => $"album-{i}").ToArray();
        List<WeakReference> images = [];
        List<WeakReference> tiles = [];
        var cache = new ArtworkCache<object>((_, _) =>
        {
            object image = new();
            images.Add(new WeakReference(image));
            return Task.FromResult<object?>(image);
        });

        Console.WriteLine("Phase,Loads,LiveImages,LiveTiles");
        bool ok = ReplaceWhileVisible(cache, paths, images, tiles);

        ok &= images.Count == Albums * (Rounds + 1);
        ok &= Check("closed", images, tiles, Retained, 0);
        cache.Invalidate(paths);
        ok &= Check("invalidated", images, tiles, 0, 0);

        images.Clear();
        tiles.Clear();
        // Data semua album tetap hidup walaupun kotak di luar layar sudah didaur ulang.
        var covers = paths.Select(path => new ArtworkThumbnail<object>(cache, path, Width, () => { })).ToArray();
        Visit(covers);
        ok &= Check("scroll", images, tiles, Retained, 0);
        for (int round = 0; round < Rounds; round++)
            Visit(covers.AsSpan(Albums - 65));
        ok &= Check("nearby", images, tiles, Retained, 0) && images.Count == Albums;
        Visit(covers.AsSpan(0, 65));
        ok &= Check("back", images, tiles, Retained, 0) && images.Count == Albums + 65;
        GC.KeepAlive(covers);
        GC.KeepAlive(cache);
        return ok ? 0 : 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Visit(ReadOnlySpan<ArtworkThumbnail<object>> covers)
    {
        foreach (var cover in covers)
            if (cover.Get() is null)
                throw new InvalidOperationException("Cover tidak terpasang.");
    }

    // Batas stack memastikan variabel lokal tidak menahan tampilan saat mengukur fase berikutnya.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ReplaceWhileVisible(ArtworkCache<object> cache, string[] paths,
        List<WeakReference> images, List<WeakReference> tiles)
    {
        var visible = BindTiles(cache, paths, tiles);
        bool ok = Check("initial", images, tiles, Albums, Albums);
        for (int round = 0; round < Rounds; round++)
            cache.Invalidate(paths);
        ok &= Check("replaced", images, tiles, Albums, Albums);
        ok &= visible.All(tile => tile.Cover is not null);
        GC.KeepAlive(visible);
        return ok;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Tile[] BindTiles(ArtworkCache<object> cache, string[] paths, List<WeakReference> tiles)
    {
        var result = new Tile[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            var tile = result[i] = new Tile();
            tiles.Add(new WeakReference(tile));
            // Pemuatan tiruan selalu sinkron.
            cache.BindAsync(tile, paths[i], Width, tile.Display).GetAwaiter().GetResult();
            if (tile.Cover is null)
                throw new InvalidOperationException("Cover tidak terpasang.");
        }
        return result;
    }

    private static bool Check(string phase, List<WeakReference> images, List<WeakReference> tiles,
        int expectedImages, int expectedTiles)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int liveImages = images.Count(item => item.IsAlive);
        int liveTiles = tiles.Count(item => item.IsAlive);
        Console.WriteLine($"{phase},{images.Count},{liveImages},{liveTiles}");
        return liveImages == expectedImages && liveTiles == expectedTiles;
    }
}
