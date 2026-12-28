using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using MusicPlayer.Library;

/// <summary>Ukur memori yang bertahan setelah scan berulang di proses LibraryLab.</summary>
internal static class ScanRetention
{
    private const int Warmup = 10;
    private const int BatchSize = 20;
    private const int Batches = 25;

    private readonly record struct Sample(long AllocatedBytes, int Gen0, int Gen1, int Gen2,
        long LiveHeapBytes, long CommittedBytes, long PrivateBytes, long WorkingSetBytes, int Handles);

    public static void Measure(LibraryScanner scanner, int tracks, TextWriter output)
    {
        // Siapkan buffer dan hangatkan pengukur sebelum titik acuan. Jangan menyimpan
        // hasil per lagu atau menambah isi CSV selama pengukuran.
        var samples = new Sample[Batches + 1];
        using var process = Process.GetCurrentProcess();
        RunScans(scanner, tracks, Warmup);
        _ = TakeSample(process, 0, 0, 0, 0);
        samples[0] = TakeSample(process, 0, 0, 0, 0);
        for (int i = 1; i <= Batches; i++)
        {
            int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
            long start = GC.GetTotalAllocatedBytes(precise: true);
            RunScans(scanner, tracks, BatchSize);
            long allocated = GC.GetTotalAllocatedBytes(precise: true) - start;
            // Hitung GC yang terjadi selama scan sebelum memaksa GC untuk sampel berikutnya.
            samples[i] = TakeSample(process, allocated, GC.CollectionCount(0) - gen0,
                GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2);
        }

        output.WriteLine("Scans,Unchanged,BatchAllocatedBytes,Gen0,Gen1,Gen2,LiveHeapBytes,CommittedBytes,PrivateBytes,WorkingSetBytes,Handles");
        for (int i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{i * BatchSize},{tracks},{s.AllocatedBytes},{s.Gen0},{s.Gen1},{s.Gen2}," +
                $"{s.LiveHeapBytes},{s.CommittedBytes},{s.PrivateBytes},{s.WorkingSetBytes},{s.Handles}"));
        }
    }

    // Pastikan variabel lokal scan terakhir sudah keluar dari stack sebelum pengambilan sampel.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunScans(LibraryScanner scanner, int tracks, int count)
    {
        for (int i = 0; i < count; i++)
        {
            var result = scanner.Scan();
            if (result.Unchanged != tracks || result.Added != 0 || result.Updated != 0 || result.Removed != 0
                || result.Errors.Count != 0 || result.UnavailableFolders.Count != 0)
                throw new InvalidOperationException("Isi library berubah atau tidak bisa dibaca saat pengukuran retensi.");
        }
    }

    private static Sample TakeSample(Process process, long allocated, int gen0, int gen1, int gen2)
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        var heap = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        process.Refresh();
        return new Sample(allocated, gen0, gen1, gen2, heap.HeapSizeBytes - heap.FragmentedBytes,
            heap.TotalCommittedBytes, process.PrivateMemorySize64, process.WorkingSet64, process.HandleCount);
    }
}
