namespace MusicPlayer.Library;

/// <summary>
/// Referensi milik baris koleksi. Gambar ditahan oleh tampilan yang aktif dan cache terbatas.
/// Setelah keduanya melepas gambar, baris yang tampil kembali dapat memuatnya lagi.
/// </summary>
public sealed class ArtworkThumbnail<T>(ArtworkCache<T> cache, string path, int width, Action changed) where T : class
{
    private WeakReference<T>? _image;
    private bool _requested;

    public T? Get()
    {
        if (_image is not null && _image.TryGetTarget(out var current))
        {
            cache.Touch(path, width);
            return current;
        }

        // Null selama pemuatan atau bila file memang tidak mempunyai cover.
        if (_requested && _image is null)
            return null;
        _requested = true;
        _image = null;
        _ = cache.BindAsync(this, path, width, Display);
        return _image is not null && _image.TryGetTarget(out var loaded) ? loaded : null;
    }

    private void Display(T? image)
    {
        _image = image is null ? null : new WeakReference<T>(image);
        changed();
    }
}
