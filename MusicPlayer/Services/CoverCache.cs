using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

/// <summary>Cache bersama untuk gambar koleksi. Semua akses dari thread UI.</summary>
public static class CoverCache
{
    private static readonly ArtworkCache<ImageSource> Images =
        new(async (path, width) => await CoverImageLoader.LoadAsync(path, width));

    public static ArtworkThumbnail<ImageSource> Thumbnail(string path, int width, Action changed) =>
        new(Images, path, width, changed);

    public static Task BindAsync(object owner, string path, int width, Action<ImageSource?> display, int slot = 0) =>
        Images.BindAsync(owner, path, width, display, slot);

    public static void Unbind(object owner) => Images.Unbind(owner);

    public static ImageSource? TryGetAny(string trackPath) => Images.TryGetAny(trackPath);

    public static void Invalidate(IEnumerable<string> trackPaths) => Images.Invalidate(trackPaths);
}
