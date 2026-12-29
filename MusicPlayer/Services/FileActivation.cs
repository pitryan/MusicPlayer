using System;
using System.Collections.Generic;
using System.Threading;

namespace MusicPlayer.Services;

/// <summary>
/// Windows bisa mengalihkan permintaan dari Explorer sejak registrasi instance, sebelum ada jendela.
/// Simpan pilihan file terakhir sampai UI siap. Aktivasi tanpa file hanya meminta jendela tampil.
/// </summary>
internal sealed class FileActivation
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _skipRestore = new();
    private IReadOnlyList<string>? _pending;
    private Action<IReadOnlyList<string>>? _forward;

    public CancellationToken RestoreToken => _skipRestore.Token;

    public void Redirect(IReadOnlyList<string> files)
    {
        Action<IReadOnlyList<string>>? forward;
        lock (_gate)
        {
            forward = _forward;
            if (forward is null)
            {
                if (files.Count > 0)
                {
                    _pending = files;
                    _skipRestore.Cancel();
                }
                return;
            }
        }
        forward(files);
    }

    /// <summary>Daftarkan penerima di UI dan ambil pilihan awal dalam satu langkah.</summary>
    public IReadOnlyList<string> Attach(IReadOnlyList<string> initial, Action<IReadOnlyList<string>> forward)
    {
        lock (_gate)
        {
            _forward = forward;
            var files = _pending ?? initial;
            _pending = null;
            return files;
        }
    }
}
