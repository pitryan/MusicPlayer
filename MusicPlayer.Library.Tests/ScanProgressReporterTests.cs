using System.Collections.Concurrent;
using MusicPlayer.Services;

namespace MusicPlayer.Library.Tests;

public sealed class ScanProgressReporterTests
{
    [Fact]
    public void BusyUiOnlyQueuesOneCallbackForTenThousandFiles()
    {
        var ui = new TestUi();
        var shown = new List<ScanProgress>();
        using var progress = new ScanProgressReporter(ui, shown.Add);

        for (int i = 200; i <= 10_000; i += 200)
            progress.Report(new(ScanStage.FindingFiles, i, 0));
        Parallel.For(1, 501, i => progress.Report(new(ScanStage.ReadingTags, i * 20, 10_000)));

        Assert.Empty(shown);
        ui.RunSingleCallback();
        Assert.Equal(new ScanProgress(ScanStage.ReadingTags, 10_000, 10_000), Assert.Single(shown));

        progress.Report(new(ScanStage.Saving, 0, 0));
        ui.RunSingleCallback();
        Assert.Equal(ScanStage.Saving, shown[1].Stage);
    }

    [Fact]
    public void ResponsiveUiSkipsIdenticalTextAndLateWorkerReports()
    {
        var ui = new TestUi();
        var shown = new List<ScanProgress>();
        using var progress = new ScanProgressReporter(ui, shown.Add);

        progress.Report(new(ScanStage.FindingFiles, 200, 0));
        ui.RunSingleCallback();
        progress.Report(new(ScanStage.FindingFiles, 400, 0));
        Assert.Empty(ui.Pending);

        progress.Report(new(ScanStage.ReadingTags, 40, 60));
        progress.Report(new(ScanStage.ReadingTags, 20, 60));
        ui.RunSingleCallback();
        progress.Report(new(ScanStage.ReadingTags, 20, 60));
        progress.Report(new(ScanStage.ReadingTags, 40, 60));
        Assert.Empty(ui.Pending);

        progress.Report(new(ScanStage.ReadingTags, 60, 60));
        progress.Report(new(ScanStage.Saving, 0, 0));
        progress.Report(new(ScanStage.ReadingTags, 60, 60));
        ui.RunSingleCallback();
        Assert.Equal([new ScanProgress(ScanStage.FindingFiles, 200, 0),
            new(ScanStage.ReadingTags, 40, 60), new(ScanStage.Saving, 0, 0)], shown);
    }

    [Fact]
    public void ReportDuringDisplaySchedulesAnotherUpdate()
    {
        var ui = new TestUi();
        var shown = new List<ScanStage>();
        Action? onReading = null;
        using var reporter = new ScanProgressReporter(ui, p =>
        {
            shown.Add(p.Stage);
            if (p.Stage == ScanStage.ReadingTags)
                onReading?.Invoke();
        });
        onReading = () => reporter.Report(new(ScanStage.Saving, 0, 0));
        reporter.Report(new(ScanStage.ReadingTags, 20, 20));
        ui.RunSingleCallback();
        ui.RunSingleCallback();
        Assert.Equal([ScanStage.ReadingTags, ScanStage.Saving], shown);
    }

    [Fact]
    public void ClosedReporterCannotOverwriteFinalStatusOrNextScan()
    {
        var ui = new TestUi();
        var shown = new List<ScanProgress>();
        var old = new ScanProgressReporter(ui, shown.Add);
        old.Report(new(ScanStage.ReadingTags, 20, 40));
        old.Dispose();
        ui.RunSingleCallback();
        Assert.Empty(shown);

        using var next = new ScanProgressReporter(ui, shown.Add);
        next.Report(new(ScanStage.FindingFiles, 200, 0));
        old.Report(new(ScanStage.Saving, 0, 0));
        ui.RunSingleCallback();
        Assert.Equal(ScanStage.FindingFiles, Assert.Single(shown).Stage);
    }

    private sealed class TestUi : SynchronizationContext
    {
        public ConcurrentQueue<Action> Pending { get; } = new();

        public override void Post(SendOrPostCallback d, object? state) => Pending.Enqueue(() => d(state));

        public void RunSingleCallback()
        {
            Assert.Single(Pending);
            Assert.True(Pending.TryDequeue(out var callback));
            callback();
        }
    }
}
