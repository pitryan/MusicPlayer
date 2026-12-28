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
        Assert.Equal(2 * buffer.Length, window.RequestedBytes);
        Assert.Equal(window.RequestedBytes, window.DecodedBytes);
        Assert.Equal(TimeSpan.FromSeconds(4d / 48000), window.DecodedDuration);
        Assert.Equal(TimeSpan.FromSeconds(2d / 48000), window.DataAfterInterval);
        Assert.Equal(0, window.Incomplete);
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
