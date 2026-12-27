using System.Runtime.CompilerServices;

namespace MusicPlayer.Library;

/// <summary>Cache dan pelanggan gambar pada satu thread UI. Satu pemuatan per file dan ukuran.</summary>
public sealed class ArtworkCache<T> where T : class
{
    private sealed record Binding(string Path, int Width, Action<T?> Display, int Slot)
    {
        public int Request { get; set; }
    }

    private sealed class Entry(string path, int width)
    {
        public string Path => path;
        public int Width => width;
        public Task<T?> Read { get; set; } = null!;
        public LinkedListNode<Entry>? Node { get; set; }
        public long Bytes { get; set; }
    }

    private readonly Func<string, int, Task<T?>> _load;
    private readonly int _maxEntries;
    private readonly long _maxBytes;
    private readonly Dictionary<string, Dictionary<int, Entry>> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> _recent = new();
    private long _bytes;
    // Callback boleh merujuk kembali ke pemiliknya tanpa membuat halaman yang ditutup tetap hidup.
    private readonly ConditionalWeakTable<object, List<Binding>> _bindings = new();
    private readonly SemaphoreSlim _gate = new(4);

    /// <param name="load">Membaca satu gambar dengan lebar decode yang diminta.</param>
    /// <param name="maxEntries">Batas entri selesai, termasuk hasil tanpa gambar.</param>
    /// <param name="maxBytes">Anggaran perkiraan piksel BGRA untuk seluruh ukuran di cache.</param>
    public ArtworkCache(Func<string, int, Task<T?>> load, int maxEntries = 256, long maxBytes = 64 * 1024 * 1024)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _load = load;
        _maxEntries = maxEntries;
        _maxBytes = maxBytes;
    }

    public T? TryGetAny(string path)
    {
        if (!_images.TryGetValue(path, out var sizes))
            return null;
        Entry? best = null;
        foreach (var entry in sizes.Values)
        {
            if (entry.Width > (best?.Width ?? 0) && entry.Read.IsCompletedSuccessfully && entry.Read.Result is not null)
                best = entry;
        }
        if (best is null)
            return null;
        Touch(best);
        return best.Read.Result;
    }

    internal void Touch(string path, int width)
    {
        if (_images.TryGetValue(path, out var sizes) && sizes.TryGetValue(width, out var entry))
            Touch(entry);
    }

    private void Touch(Entry entry)
    {
        if (entry.Node is not { } node || node == _recent.First)
            return;
        _recent.Remove(node);
        _recent.AddFirst(node);
    }

    public Task BindAsync(object owner, string path, int width, Action<T?> display, int slot = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        var bindings = _bindings.GetOrCreateValue(owner);
        bindings.RemoveAll(item => item.Slot == slot);
        var binding = new Binding(path, width, display, slot);
        bindings.Add(binding);
        return RefreshAsync(bindings, binding);
    }

    public void Unbind(object owner)
    {
        if (_bindings.TryGetValue(owner, out var bindings))
            bindings.Clear();
    }

    private async Task RefreshAsync(List<Binding> bindings, Binding binding)
    {
        int request = ++binding.Request;
        if (!_images.TryGetValue(binding.Path, out var sizes))
            _images[binding.Path] = sizes = new();
        if (!sizes.TryGetValue(binding.Width, out var entry))
        {
            entry = new Entry(binding.Path, binding.Width);
            sizes.Add(binding.Width, entry);
            entry.Read = LoadAsync(entry, sizes);
        }
        else
        {
            Touch(entry);
        }

        var image = await entry.Read;
        // Entri boleh terbuang sebelum semua penunggu dilayani. Hanya edit atau rebind membatalkan hasilnya.
        if (request == binding.Request && bindings.Any(item => ReferenceEquals(item, binding)))
            binding.Display(image);
    }

    private async Task<T?> LoadAsync(Entry entry, Dictionary<int, Entry> sizes)
    {
        await _gate.WaitAsync();
        try
        {
            if (_images.GetValueOrDefault(entry.Path) != sizes)
                return null;
            var image = await _load(entry.Path, entry.Width);
            if (_images.GetValueOrDefault(entry.Path) == sizes)
                Remember(entry, image);
            return image;
        }
        catch
        {
            if (_images.GetValueOrDefault(entry.Path) == sizes)
                Remove(entry);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Hanya hasil yang selesai dihitung. Estimasi sampul persegi BGRA, bukan ukuran file terkompresi.
    private void Remember(Entry entry, T? image)
    {
        long pixels = (long)entry.Width * entry.Width;
        if (image is not null && pixels > _maxBytes / 4)
        {
            Remove(entry);
            return;
        }

        entry.Bytes = image is null ? 0 : pixels * 4;
        while (_recent.Count >= _maxEntries || _bytes > _maxBytes - entry.Bytes)
            Remove(_recent.Last!.Value);
        entry.Node = _recent.AddFirst(entry);
        _bytes += entry.Bytes;
    }

    private void Remove(Entry entry)
    {
        var sizes = _images[entry.Path];
        sizes.Remove(entry.Width);
        if (sizes.Count == 0)
            _images.Remove(entry.Path);
        if (entry.Node is { } node)
        {
            _recent.Remove(node);
            _bytes -= entry.Bytes;
            entry.Node = null;
        }
    }

    public void Invalidate(IEnumerable<string> paths)
    {
        var changed = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (changed.Count == 0)
            return;
        foreach (string path in changed)
        {
            if (_images.TryGetValue(path, out var sizes))
                foreach (var entry in sizes.Values.ToArray())
                    Remove(entry);
        }

        foreach (var (_, bindings) in _bindings)
        {
            foreach (var binding in bindings.Where(item => changed.Contains(item.Path)).ToArray())
            {
                binding.Display(null);
                _ = RefreshAsync(bindings, binding);
            }
        }
    }
}
