using System.Diagnostics;

namespace MusicPlayer.Audio;

// Satu penulis (thread audio), satu pembaca (UI). Setiap slot ditulis sekali dan baru boleh
// dibaca setelah jumlahnya dipublikasikan. Tidak menyimpan sampel audio atau menulis log di Read.
public sealed partial class PcmOutputProvider
{
    private readonly (long Tick, int Requested, int Decoded)[] _reads = new (long, int, int)[8192];
    private int _readCount;

    internal int ReadCount => Volatile.Read(ref _readCount);

    partial void RecordRead(int requested, int decoded)
    {
        int i = _readCount;
        if (i >= _reads.Length)
            return;
        _reads[i] = (Stopwatch.GetTimestamp(), requested, decoded);
        Volatile.Write(ref _readCount, i + 1);
    }

    // Hitung byte pada [start, end). Sertakan interval yang melintasi kedua batas agar
    // kemacetan tepat saat scan dimulai atau berakhir tidak hilang dari pengukuran.
    internal ReadSummary MeasureReads(int start, int end)
    {
        if (start < 1 || start >= end || end >= ReadCount)
            throw new InvalidOperationException("Need PCM reads before, during and after the observation.");

        int incomplete = 0;
        long requested = 0, decoded = 0;
        for (int i = start; i < end; i++)
        {
            var read = _reads[i];
            requested += read.Requested;
            decoded += read.Decoded;
            if (read.Decoded != read.Requested)
                incomplete++;
        }

        // WASAPI bisa meminta buffer lebih besar setelah selang yang panjang.
        int longest = start;
        long Interval(int i) => _reads[i].Tick - _reads[i - 1].Tick;
        for (int i = start + 1; i <= end; i++)
            if (Interval(i) > Interval(longest))
                longest = i;

        TimeSpan Duration(long bytes) => TimeSpan.FromSeconds((double)bytes / WaveFormat.AverageBytesPerSecond);
        return new ReadSummary(end - start, incomplete, requested, decoded, Duration(decoded),
            Stopwatch.GetElapsedTime(_reads[longest - 1].Tick, _reads[longest].Tick), Duration(_reads[longest].Decoded));
    }

    internal readonly record struct ReadSummary(
        int Reads, int Incomplete, long RequestedBytes, long DecodedBytes, TimeSpan DecodedDuration,
        TimeSpan LongestInterval, TimeSpan DataAfterInterval);
}
