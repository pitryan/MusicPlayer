using System.Runtime.CompilerServices;

namespace MusicPlayer.Library;

/// <summary>Cache dan pelanggan gambar pada satu thread UI. Satu pemuatan per file dan ukuran.</summary>
public sealed class ArtworkCache<T>(Func<string, int, Task<T?>> load) where T : class
{
    private sealed record Binding(string Path, int Width, Action<T?> Display, int Slot);

    private readonly Dictionary<string, Dictionary<int, Task<T?>>> _images = new(StringComparer.OrdinalIgnoreCase);
    // Callback boleh merujuk kembali ke pemiliknya tanpa membuat halaman yang ditutup tetap hidup.
    private readonly ConditionalWeakTable<object, List<Binding>> _bindings = new();
    private readonly SemaphoreSlim _gate = new(4);

    public T? TryGetAny(string path)
    {
        if (!_images.TryGetValue(path, out var sizes))
            return null;
        return sizes.OrderByDescending(pair => pair.Key)
            .Select(pair => pair.Value.IsCompletedSuccessfully ? pair.Value.Result : null)
            .FirstOrDefault(image => image is not null);
    }

    public Task BindAsync(object owner, string path, int width, Action<T?> display, int slot = 0)
    {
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
        if (!_images.TryGetValue(binding.Path, out var sizes))
            _images[binding.Path] = sizes = new();
        if (!sizes.TryGetValue(binding.Width, out var task))
            sizes[binding.Width] = task = LoadAsync(binding.Path, binding.Width, sizes);

        var image = await task;
        // Penggantian artwork membuang seluruh kamus ukuran lama. Hasil lama tidak boleh tampil kembali.
        if (_images.GetValueOrDefault(binding.Path) == sizes && bindings.Any(item => ReferenceEquals(item, binding)))
            binding.Display(image);
    }

    private async Task<T?> LoadAsync(string path, int width, Dictionary<int, Task<T?>> sizes)
    {
        await _gate.WaitAsync();
        try
        {
            return _images.GetValueOrDefault(path) == sizes ? await load(path, width) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate(IEnumerable<string> paths)
    {
        var changed = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (changed.Count == 0)
            return;
        foreach (string path in changed)
            _images.Remove(path);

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
