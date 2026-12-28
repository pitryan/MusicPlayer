using System.Diagnostics;

namespace MusicPlayer.Audio;

// Satu penulis (thread audio), satu pembaca (UI). Nomor bacaan terus maju, sedangkan slot
// dipakai ulang. Tidak menyimpan sampel audio atau menulis log di Read.
public sealed partial class PcmOutputProvider
{
    internal const int ReadCapacity = 8192;
    private readonly (long Tick, int Requested, int Decoded, bool NextStarted)[] _reads = new (long, int, int, bool)[ReadCapacity];
    private int _readCount;

    internal int ReadCount => Volatile.Read(ref _readCount);

    // Untuk antrean dua lagu tanpa seek. Ambil identitas dan posisi dalam lock yang sama
    // karena posisi kembali ke nol saat decoder berganti, sebelum UI menerima notifikasi.
    internal TimeSpan QueuePosition(NAudio.Wave.WaveStream first, TimeSpan firstDuration)
    {
        lock (_gate)
            return ReferenceEquals(_source, first) ? _source.CurrentTime : firstDuration + _source.CurrentTime;
    }

    partial void RecordRead(int requested, int decoded, bool nextStarted)
    {
        int i = _readCount;
        _reads[i % ReadCapacity] = (Stopwatch.GetTimestamp(), requested, decoded, nextStarted);
        Volatile.Write(ref _readCount, i + 1);
    }

    // Hitung byte pada [start, end). Sertakan interval yang melintasi kedua batas agar
    // kemacetan tepat saat scan dimulai atau berakhir tidak hilang dari pengukuran.
    internal ReadSummary MeasureReads(int start, int end)
    {
        if (start < 1 || start >= end || end >= ReadCount)
            throw new InvalidOperationException("Need PCM reads before, during and after the observation.");

        // start - 1 juga diperlukan. Slot pada ReadCount bisa sedang ditulis oleh thread audio.
        void CheckRetained()
        {
            if (ReadCount - (start - 1) >= ReadCapacity)
                throw new InvalidOperationException("PCM observation expired. Measure shorter intervals.");
        }
        CheckRetained();

        int incomplete = 0, transitions = 0;
        long requested = 0, decoded = 0;
        for (int i = start; i < end; i++)
        {
            var read = _reads[i % ReadCapacity];
            requested += read.Requested;
            decoded += read.Decoded;
            if (read.Decoded != read.Requested)
                incomplete++;
            if (read.NextStarted)
                transitions++;
        }

        // WASAPI bisa meminta buffer lebih besar setelah selang yang panjang.
        int longest = start;
        long Interval(int i) => _reads[i % ReadCapacity].Tick - _reads[(i - 1) % ReadCapacity].Tick;
        for (int i = start + 1; i <= end; i++)
            if (Interval(i) > Interval(longest))
                longest = i;

        long longestTicks = Interval(longest);
        int after = _reads[longest % ReadCapacity].Decoded;
        // Pastikan penulis tidak menyusul selama UI membaca slot. Hanya UI yang melakukan pemeriksaan ini.
        Interlocked.MemoryBarrier();
        CheckRetained();
        TimeSpan Duration(long bytes) => TimeSpan.FromSeconds((double)bytes / WaveFormat.AverageBytesPerSecond);
        return new ReadSummary(end - start, incomplete, transitions, requested, decoded, Duration(decoded),
            Stopwatch.GetElapsedTime(0, longestTicks), Duration(after));
    }

    internal readonly record struct ReadSummary(
        int Reads, int Incomplete, int Transitions, long RequestedBytes, long DecodedBytes, TimeSpan DecodedDuration,
        TimeSpan LongestInterval, TimeSpan DataAfterInterval);
}
