using NAudio.Wave;

namespace MusicPlayer.Audio.Tests;

// Hanya pada konfigurasi ScanPlayback. Semua bacaan dilakukan tanpa perangkat audio.
public sealed class ScanPlaybackTests
{
    private static RawSourceWaveStream Silence(int frames) =>
        new(new MemoryStream(new byte[frames * 2]), new WaveFormat(48000, 16, 1));

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    public void SilentSourceAndGaplessTransitionSupplyFullOutputBuffers(int bits)
    {
        using var first = Silence(3);
        using var next = Silence(5);
        var output = new PcmOutputProvider(first, new WaveFormat(48000, bits, 1));
        Assert.True(output.ReplaceNext(null, next));
        var buffer = new byte[2 * output.WaveFormat.BlockAlign];
        for (int i = 0; i < 4; i++)
            Assert.Equal(buffer.Length, output.Read(buffer));

        var window = output.MeasureReads(1, 3);
        Assert.Equal(2, window.Reads);
        Assert.Equal(1, window.Transitions);
        Assert.Equal(2 * buffer.Length, window.RequestedBytes);
        Assert.Equal(window.RequestedBytes, window.DecodedBytes);
        Assert.Equal(TimeSpan.FromSeconds(4d / 48000), window.DecodedDuration);
        Assert.Equal(TimeSpan.FromSeconds(2d / 48000), window.DataAfterInterval);
        Assert.Equal(0, window.Incomplete);
    }

    [Fact]
    public void TransitionBelongsOnlyToWindowContainingFirstReadOfNextTrack()
    {
        using var first = Silence(4);
        using var next = Silence(6);
        var output = new PcmOutputProvider(first, first.WaveFormat);
        Assert.True(output.ReplaceNext(null, next));
        var buffer = new byte[4];
        for (int i = 0; i < 5; i++)
            output.Read(buffer);

        // Bacaan setelah jendela pertama ikut mengukur selang waktu, tapi bukan pergantian lagu.
        Assert.Equal(0, output.MeasureReads(1, 2).Transitions);
        Assert.Equal(1, output.MeasureReads(2, 3).Transitions);
        Assert.Equal(0, output.MeasureReads(3, 4).Transitions);
    }

    [Fact]
    public void QueuePositionIncludesFirstTrackWhenSourceChangesMidRead()
    {
        using var first = Silence(720);
        using var next = Silence(1440);
        var output = new PcmOutputProvider(first, first.WaveFormat);
        Assert.True(output.ReplaceNext(null, next));
        var duration = first.TotalTime;
        var buffer = new byte[960];
        output.Read(buffer);
        Assert.Equal(TimeSpan.FromMilliseconds(10), output.QueuePosition(first, duration));
        output.Read(buffer);
        Assert.Equal(TimeSpan.FromMilliseconds(5), output.CurrentTime);
        Assert.Equal(TimeSpan.FromMilliseconds(20), output.QueuePosition(first, duration));
    }

    [Fact]
    public void PartialLastReadAndSubsequentPaddingAreCountedOnlyInsideWindow()
    {
        using var source = Silence(5);
        var output = new PcmOutputProvider(source, source.WaveFormat);
        var buffer = new byte[4];
        for (int i = 0; i < 5; i++)
            Assert.Equal(buffer.Length, output.Read(buffer));

        // Lewati dua frame pertama. Sisanya dua frame, satu frame, lalu hening pengganti.
        var window = output.MeasureReads(1, 4);
        Assert.Equal(12, window.RequestedBytes);
        Assert.Equal(6, window.DecodedBytes);
        Assert.Equal(2, window.Incomplete);
        Assert.Equal(0, window.Transitions);
    }

    [Fact]
    public void BufferDurationReflectsDecodedFramesEvenWhenRequestSizeChanges()
    {
        using var source = Silence(1920);
        var output = new PcmOutputProvider(source, source.WaveFormat);
        output.Read(new byte[960]);
        output.Read(new byte[1920]);
        output.Read(new byte[960]);
        output.Read(new byte[960]);

        var window = output.MeasureReads(1, 3);
        Assert.Equal(TimeSpan.FromMilliseconds(30), window.DecodedDuration);
        Assert.Equal(0, window.Incomplete);
    }

    [Fact]
    public void PauseAndSeekDoNotCountAsDecodedSilence()
    {
        using var source = Silence(10);
        var output = new PcmOutputProvider(source, source.WaveFormat);
        var buffer = new byte[4];
        output.Read(buffer);
        output.IsPaused = true;
        output.Read(buffer);
        output.IsPaused = false;
        output.BeginSeek();
        output.Read(buffer);
        output.EndSeek();
        output.Read(buffer);

        var window = output.MeasureReads(1, 3);
        Assert.Equal(8, window.RequestedBytes);
        Assert.Equal(0, window.DecodedBytes);
        Assert.Equal(2, window.Incomplete);
    }

    [Fact]
    public void WindowAcrossSecondWrapCountsPaddingAndDecodedDataOnce()
    {
        int offset = 2 * PcmOutputProvider.ReadCapacity - 2;
        using var source = Silence(offset + 10);
        var output = new PcmOutputProvider(source, source.WaveFormat);
        var frame = new byte[2];
        for (int i = 0; i < offset; i++)
            output.Read(frame);

        output.Read(frame);
        output.IsPaused = true;
        output.Read(frame);
        output.IsPaused = false;
        output.Read(new byte[4]);
        output.Read(frame);

        Assert.Equal(offset + 4, output.ReadCount);
        var window = output.MeasureReads(offset, offset + 3);
        Assert.Equal(3, window.Reads);
        Assert.Equal(8, window.RequestedBytes);
        Assert.Equal(6, window.DecodedBytes);
        Assert.Equal(1, window.Incomplete);
    }

    [Fact]
    public void OverwrittenWindowIsRejectedInsteadOfReportingNewerData()
    {
        using var source = Silence(PcmOutputProvider.ReadCapacity + 10);
        var output = new PcmOutputProvider(source, source.WaveFormat);
        var frame = new byte[2];
        for (int i = 0; i < PcmOutputProvider.ReadCapacity + 4; i++)
            output.Read(frame);

        Assert.Throws<InvalidOperationException>(() => output.MeasureReads(1, 3));
        int end = output.ReadCount - 1;
        Assert.Equal(2, output.MeasureReads(end - 2, end).Reads);
    }

    [Fact]
    public void MeasurementRequiresReadsBeforeDuringAndAfter()
    {
        using var source = Silence(10);
        var output = new PcmOutputProvider(source, source.WaveFormat);
        var buffer = new byte[4];
        output.Read(buffer);
        output.Read(buffer);
        Assert.Throws<InvalidOperationException>(() => output.MeasureReads(0, 1));
        Assert.Throws<InvalidOperationException>(() => output.MeasureReads(1, 1));
        Assert.Throws<InvalidOperationException>(() => output.MeasureReads(1, 2));
        output.Read(buffer);
        Assert.Equal(1, output.MeasureReads(1, 2).Reads);
    }
}
