using System.Globalization;
using Microsoft.Data.Sqlite;
using MusicPlayer.Library;

/// <summary>Ukur scanner asli di folder terpisah, tanpa membuka database atau lagu pengguna.</summary>
internal static class ScanProfile
{
    private const int Files = 1000;
    private const int Batch = 10;
    private const int Rounds = 6;

    public static int Run()
    {
        var root = Directory.CreateTempSubdirectory("AppMus-Scan-");
        try
        {
            string music = Path.Combine(root.FullName, "Music");
            string Song(int i) => Path.Combine(music, $"Album-{i / Batch:D3}", $"{i:D4}.flac");
            string fixtures = Path.Combine(AppContext.BaseDirectory, "TestData", "Scanner");
            byte[] first = File.ReadAllBytes(Path.Combine(fixtures, "first.flac"));
            byte[] second = File.ReadAllBytes(Path.Combine(fixtures, "second.flac"));
            for (int i = 0; i < Files; i++)
            {
                if (i % Batch == 0)
                    Directory.CreateDirectory(Path.GetDirectoryName(Song(i))!);
                File.WriteAllBytes(Song(i), first);
            }

            Console.WriteLine("Round,Phase,Added,Updated,Removed,Unchanged,PrepareMs,FindMs,TagsMs,SaveMs,TotalMs,AllocatedBytes");
            for (int round = 0; round < Rounds; round++)
            {
                var database = new LibraryDatabase(Path.Combine(root.FullName, $"scan-{round}.db"));
                if (database.AddFolder(music).Status != AddFolderStatus.Added)
                    throw new InvalidOperationException("Folder uji tidak terdaftar.");
                var scanner = new LibraryScanner(database);
                Measure(scanner, round, "initial", Files, 0, 0, 0);
                Measure(scanner, round, "unchanged", 0, 0, 0, Files);

                // Dua fixture berbeda ukuran dan judul. Tukar arah tiap putaran supaya
                // selalu ada sepuluh tag baru dan sepuluh perubahan path.
                bool even = round % 2 == 0;
                for (int i = 0; i < Batch; i++)
                {
                    File.WriteAllBytes(Song(i), even ? second : first);
                    string original = Song(i + Batch);
                    string renamed = Path.ChangeExtension(original, ".moved.flac");
                    File.Move(even ? original : renamed, even ? renamed : original);
                }
                Measure(scanner, round, "mixed", Batch, Batch, Batch, Files - 2 * Batch);
                Measure(scanner, round, "recheck", 0, 0, 0, Files);

                var edited = database.GetTracksByPath(Enumerable.Range(0, Batch).Select(Song));
                string expected = even ? "Second Title" : "First Title";
                if (database.CountTracks() != Files || edited.Count != Batch || edited.Values.Any(t => t.Title != expected))
                    throw new InvalidOperationException($"Putaran {round}: jumlah atau judul lagu tidak sesuai.");
            }
            return 0;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }

    private static void Measure(LibraryScanner scanner, int round, string phase, int added, int updated, int removed, int unchanged)
    {
        // Pembacaan tag memakai beberapa thread. Hitung alokasi managed seluruh proses.
        long start = GC.GetTotalAllocatedBytes(precise: true);
        var result = scanner.Scan(out var times);
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - start;
        if ((result.Added, result.Updated, result.Removed, result.Unchanged) != (added, updated, removed, unchanged)
            || result.Errors.Count != 0 || result.UnavailableFolders.Count != 0)
            throw new InvalidOperationException($"Putaran {round} ({phase}): hasil scan tidak sesuai. {result}");

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{round},{phase},{result.Added},{result.Updated},{result.Removed},{result.Unchanged}," +
            $"{times.Preparation.TotalMilliseconds:F3},{times.FindingFiles.TotalMilliseconds:F3}," +
            $"{times.ReadingTags.TotalMilliseconds:F3},{times.Saving.TotalMilliseconds:F3}," +
            $"{result.Elapsed.TotalMilliseconds:F3},{allocated}"));
    }
}
