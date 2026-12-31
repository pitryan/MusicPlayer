using System.Collections.ObjectModel;

namespace MusicPlayer.Library.Tests;

public sealed partial class TrackQueueTests
{
    [Fact]
    public void UndoRemove_RestoresOnlyTheSelectedOccurrenceOnce()
    {
        PlayQueue([A, B, C, B, D], 0);
        Assert.Null(_queue.PendingUndo);
        var original = _upNext.ToArray();
        _queue.Remove(original[2]);
        _queue.Remove(original[2]); // menu lama
        Assert.Equal(QueueEdit.Remove, _queue.PendingUndo);
        Assert.True(_queue.Undo());
        Assert.Same(A, _queue.Current);
        Assert.Empty(_queue.Previous);
        Assert.Equal([B, C, B, D], UpNextTracks);
        Assert.Same(original[0], _upNext[0]);
        Assert.Same(original[1], _upNext[1]);
        Assert.Same(original[3], _upNext[3]);
        Assert.NotSame(_upNext[0], _upNext[2]);
        Assert.False(_queue.Undo());
        Assert.Null(_queue.PendingUndo);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoRestoresShuffleOrderAndManualEntries(bool clear)
    {
        PlayQueue([A, B, C, B, D], 0);
        _queue.SetShuffle(true);
        _queue.PlayNext(E);
        _queue.Add(E);
        var before = _queue.Snapshot(TimeSpan.Zero)!;
        if (clear)
            _queue.Clear();
        else
            _queue.Remove(_upNext[2]);

        Assert.True(_queue.Undo());
        Assert.True(_queue.IsShuffle);
        Assert.Equal(before.UpNext, _queue.Snapshot(TimeSpan.Zero)!.UpNext);
        _queue.SetShuffle(false);
        Assert.Equal([E, B, C, B, D, E], UpNextTracks);
    }

    [Fact]
    public void UndoClear_LatestEditWinsAndEmptyClearDoesNotReplaceIt()
    {
        PlayQueue([A, B, C, D], 1);
        _queue.Remove(_upNext[0]);
        _queue.Clear();
        _queue.Clear();
        Assert.Equal(QueueEdit.Clear, _queue.PendingUndo);
        Assert.True(_queue.Undo());
        Assert.Same(B, _queue.Current);
        Assert.Equal([A], _queue.Previous);
        Assert.Equal([D], UpNextTracks);
        Assert.False(_queue.Undo());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoLastManualSong_DiscardsOnlyNewAutoplayRows(bool clear)
    {
        UseAutoplay();
        PlayQueue([A, B], 0);
        if (clear)
            _queue.Clear();
        else
            _queue.Remove(_upNext.Single());
        Assert.Equal(TrackQueue<Entry>.AutoplayCount, _upNext.Count);
        Assert.True(_queue.Undo());
        Assert.Same(B, Assert.Single(_upNext).Track);
        Assert.False(_upNext[0].IsAutoplay);
    }

    [Fact]
    public void UndoAutoplayRemoval_PutsBackTheSuggestionWithoutRepicking()
    {
        UseAutoplay();
        PlayQueue([A], 0);
        var before = _upNext.ToArray();
        _queue.Remove(before[2]);
        _queue.AutoplaySource = (_, _, _) => throw new InvalidOperationException("Unexpected refill");
        Assert.True(_queue.Undo());
        Assert.Equal(before.Select(e => e.Track), UpNextTracks);
        Assert.All(_upNext, e => Assert.True(e.IsAutoplay));
        Assert.Same(before[3], _upNext[3]);
    }

    [Fact]
    public void UndoReplace_RestoresUpcomingAndModeWithoutSwitchingBackToTheOldSong()
    {
        PlayQueue([A, B, C, B], 0);
        _queue.Start([D, E], 1, enableShuffle: true);
        PlayChosen(E);
        Assert.True(_queue.IsShuffle);
        Assert.Equal(QueueEdit.Replace, _queue.PendingUndo);
        var before = _queue.Previous.ToArray();
        Assert.True(_queue.Undo());
        Assert.False(_queue.IsShuffle);
        Assert.Same(E, _queue.Current);
        Assert.Equal(before, _queue.Previous);
        Assert.Equal([B, C, B], UpNextTracks);
        Assert.True(Next().Played);
        Assert.Same(B, _queue.Current);
        Assert.Equal([E], _queue.Previous);
    }

    [Fact]
    public void UndoReplace_WithAutoplayAndARealReorder_ExpiresOnDrag()
    {
        var items = new ObservableCollection<Entry>();
        var queue = new TrackQueue<Entry>(items, (t, automatic) => new Entry(t, automatic));
        queue.AutoplaySource = (_, _, _) => [C, D];
        queue.SetAutoplay(true);
        queue.Start([A, B], 0);
        queue.MoveTo(A, false);
        queue.Start([E], 0);
        queue.MoveTo(E, false);
        queue.TopUpAutoplay();
        Assert.True(queue.Undo());
        Assert.Same(B, items.Single().Track);
        queue.Start([A, B, C], 0);
        queue.MoveTo(A, false);
        items.Move(0, 1);
        Assert.False(queue.Undo());
        Assert.Equal([C, B], items.Select(e => e.Track));
    }

    [Fact]
    public void UndoReplace_RestoresAlreadyShuffledEntriesAndTheirOriginalIndices()
    {
        PlayQueue([A, B, C, B, D], 0);
        _queue.SetShuffle(true);
        _queue.PlayNext(E);
        var before = _queue.Snapshot(TimeSpan.Zero)!;
        PlayQueue([C, A, D], 1);
        Assert.True(_queue.Undo());
        Assert.True(_queue.IsShuffle);
        Assert.Equal(before.UpNext, _queue.Snapshot(TimeSpan.Zero)!.UpNext);
        _queue.SetShuffle(false);
        Assert.Equal([E, B, C, B, D], UpNextTracks);
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("add")]
    [InlineData("reorder")]
    public void Undo_PreservesDirectChangesToNonObservableLists(string edit)
    {
        PlayQueue([A, B, B, C], 0);
        _queue.Remove(_upNext[2]);
        switch (edit)
        {
            case "remove": _upNext.RemoveAt(0); break;
            case "add": _upNext.Add(new Entry(E, false)); break;
            case "reorder": _upNext.Reverse(); break;
        }
        var edited = _upNext.ToArray();
        Assert.Null(_queue.PendingUndo);
        Assert.False(_queue.Undo());
        Assert.Equal(edited, _upNext);
    }

    [Fact]
    public void Undo_DirectDragAndLaterRemovalPublishTheRightState()
    {
        var items = new ObservableCollection<Entry>();
        var queue = new TrackQueue<Entry>(items, (t, automatic) => new Entry(t, automatic));
        var events = new List<QueueEdit?>();
        queue.UndoChanged += () => events.Add(queue.PendingUndo);
        queue.Start([A, B, C, D], 0);
        queue.MoveTo(A, false);
        queue.Remove(items[1]);
        items.Move(0, 1);
        Assert.False(queue.Undo());
        queue.Remove(items[0]);
        Assert.True(queue.Undo());
        Assert.Equal([D, B], items.Select(e => e.Track));
        Assert.Equal(new QueueEdit?[] { QueueEdit.Remove, null, QueueEdit.Remove, null }, events);
    }

    [Fact]
    public void Undo_AppliesLaterMetadataAndMovesToSavedTracks()
    {
        PlayQueue([A, B, B, C], 0);
        _queue.Clear();
        _queue.ReplaceTracks(t => t == B ? t with { Title = "Updated" } : null);
        _queue.ReplaceTracks(t => t with { FilePath = "Moved/" + t.FilePath });
        Assert.True(_queue.Undo());
        Assert.Equal(["Updated", "Updated", "C"], UpNextTracks.Select(t => t.Title));
        Assert.Equal(new[] { B, B, C }.Select(t => "Moved/" + t.FilePath), UpNextTracks.Select(t => t.FilePath));
    }

    [Theory]
    [InlineData("next")]
    [InlineData("previous")]
    [InlineData("skip")]
    [InlineData("playNext")]
    [InlineData("add")]
    [InlineData("batch")]
    [InlineData("shuffle")]
    [InlineData("repeat")]
    [InlineData("autoplay")]
    [InlineData("stop")]
    [InlineData("restore")]
    public void Undo_DoesNotOverwriteLaterChanges(string action)
    {
        PlayQueue([A, B, C, D, E], 1);
        var session = _queue.Snapshot(TimeSpan.Zero)!;
        _queue.Remove(_upNext[1]);
        switch (action)
        {
            case "next": Next(); break;
            case "previous": _queue.StepBack(); break;
            case "skip": _queue.SkipTo(_upNext[1]); break;
            case "playNext": _queue.PlayNext(A); break;
            case "add": _queue.Add(B); break;
            case "batch": _queue.EnqueueSelection([A, B], true); break;
            case "shuffle": _queue.SetShuffle(true); break;
            case "repeat": _queue.SetRepeat(true); break;
            case "autoplay": _queue.SetAutoplay(true); break;
            case "stop": _queue.Stop(); break;
            case "restore": _queue.Restore(session, Library(A, B, C, D, E)); break;
        }
        var latest = _upNext.ToArray();
        Assert.False(_queue.Undo());
        Assert.Equal(latest, _upNext);
    }
}
