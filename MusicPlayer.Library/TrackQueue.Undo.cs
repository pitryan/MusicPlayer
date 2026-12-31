using System.Collections.Specialized;

namespace MusicPlayer.Library;

public enum QueueEdit { Remove, Clear, Replace }

public sealed partial class TrackQueue<TEntry>
{
    // Satu langkah, hanya di memori. Jangan tahan objek baris UI beserta bitmap-nya.
    private readonly record struct SavedRow(Track Track, bool IsAutoplay, int OriginalIndex);
    private sealed record UndoState(QueueEdit Edit, bool Shuffle, SavedRow[] Rows,
        int RemovedIndex = -1, int Remaining = 0);

    private UndoState? _undo;
    private TEntry[]? _expectedOrder;
    public QueueEdit? PendingUndo => _undo is not null && OrderStillMatches() ? _undo.Edit : null;
    public event Action? UndoChanged;

    private UndoState? SaveUpcoming(QueueEdit edit)
    {
        if (UpNext.Count == 0)
            return null;

        var original = OriginalIndices();
        var rows = new SavedRow[UpNext.Count];
        for (int i = 0; i < rows.Length; i++)
        {
            var entry = UpNext[i];
            rows[i] = new SavedRow(entry.Track, entry.IsAutoplay, original.GetValueOrDefault(entry, -1));
        }
        return new UndoState(edit, IsShuffle, rows);
    }

    private void SetUndo(UndoState? state)
    {
        if (ReferenceEquals(_undo, state))
            return;

        // WinUI juga bisa mengurutkan langsung lewat drag-and-drop pada koleksi bersama.
        if (UpNext is INotifyCollectionChanged observable)
        {
            if (_undo is null)
                observable.CollectionChanged += OnQueueEdited;
            else if (state is null)
                observable.CollectionChanged -= OnQueueEdited;
        }
        else
        {
            // IList biasa tidak memberi tahu saat pemiliknya mengubah urutan. Cek baris yang masih
            // ada sebelum menimpa perubahan itu. WinUI memakai ObservableCollection dan melewati ini.
            _expectedOrder = state is null ? null : UpNext.ToArray();
        }
        _undo = state;
        UndoChanged?.Invoke();
    }

    private void OnQueueEdited(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Saat Play from Here memilih lagu terakhir, ShowTrack masih bisa mengisi Autoplay.
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex == UpNext.Count - 1 &&
            e.NewItems?[0] is TEntry { IsAutoplay: true })
            return;
        SetUndo(null);
    }

    private bool OrderStillMatches()
    {
        if (_expectedOrder is not { } expected)
            return true;
        if (UpNext.Count < expected.Length)
            return false;
        for (int i = 0; i < UpNext.Count; i++)
        {
            if (i < expected.Length ? !ReferenceEquals(UpNext[i], expected[i]) : !UpNext[i].IsAutoplay)
                return false;
        }
        return true;
    }

    private void UpdateUndoTracks(Func<Track, Track?> replacement)
    {
        if (_undo is not { Rows: var rows })
            return;
        for (int i = 0; i < rows.Length; i++)
        {
            if (replacement(rows[i].Track) is { } updated)
                rows[i] = rows[i] with { Track = updated };
        }
    }

    /// <summary>
    /// Kembalikan hanya Playing Next dan mode Shuffle. Lagu aktif, posisi, dan Previous tetap berjalan
    /// seperti biasa. Tidak ada pemanggilan MoveTo, pemutaran ulang, atau pengacakan ulang.
    /// </summary>
    public bool Undo()
    {
        if (_undo is not { } saved)
            return false;
        bool unchanged = OrderStillMatches();
        SetUndo(null);
        if (!unchanged)
            return false;

        if (saved.Edit == QueueEdit.Remove)
        {
            // Penghapusan lagu terakhir bisa memicu Autoplay. Buang hanya tambahan sejak penghapusan.
            while (UpNext.Count > saved.Remaining)
                UpNext.RemoveAt(UpNext.Count - 1);
            var row = saved.Rows[0];
            var entry = _createEntry(row.Track, row.IsAutoplay);
            if (row.OriginalIndex >= 0)
                _originalOrder.Insert(row.OriginalIndex, entry);
            UpNext.Insert(saved.RemovedIndex, entry);
        }
        else
        {
            IsShuffle = saved.Shuffle;
            RestoreUpcoming(saved.Rows.Select(row =>
                (_createEntry(row.Track, row.IsAutoplay), row.OriginalIndex)).ToList());
        }
        return true;
    }
}
