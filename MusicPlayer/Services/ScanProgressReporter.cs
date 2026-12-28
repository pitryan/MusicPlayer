using System;
using System.Threading;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

/// <summary>
/// Satu reporter per scan. Selama UI sibuk, cukup antrekan satu callback yang mengambil kemajuan terbaru.
/// Dibuat dan ditutup di UI thread, sedangkan Report bisa dipanggil beberapa pembaca tag sekaligus.
/// </summary>
internal sealed class ScanProgressReporter(SynchronizationContext ui, Action<ScanProgress> display)
    : IProgress<ScanProgress>, IDisposable
{
    private readonly Lock _gate = new();
    private ScanProgress? _latest;
    private bool _queued;
    private bool _closed;

    public void Report(ScanProgress value)
    {
        lock (_gate)
        {
            if (_closed)
                return;

            if (_latest is { } last)
            {
                // Urutan laporan pekerja paralel bisa terbalik. Tanpa total, UI hanya menampilkan nama tahap.
                if (value.Stage < last.Stage)
                    return;
                if (value.Stage == last.Stage && (value.Total == 0 || value.Done <= last.Done))
                    return;
            }

            _latest = value;
            if (_queued)
                return;
            _queued = true;
        }

        ui.Post(static state => ((ScanProgressReporter)state!).Deliver(), this);
    }

    private void Deliver()
    {
        ScanProgress latest;
        lock (_gate)
        {
            if (_closed)
                return;
            latest = _latest!;
            _queued = false;
        }
        display(latest);
    }

    public void Dispose()
    {
        // Callback yang masih di antrean tidak boleh menimpa hasil akhir atau status scan berikutnya.
        lock (_gate)
            _closed = true;
    }
}
