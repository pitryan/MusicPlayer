using System.Globalization;
using Microsoft.Data.Sqlite;
using MusicPlayer.Library;

/// <summary>Ukur scanner asli dengan database sementara, memakai fixture atau salinan library.</summary>
internal static class ScanProfile
{
    private const string Header = "Round,Phase,Added,Updated,Removed,Unchanged,PrepareMs,FindMs,TagsMs,SaveMs,TotalMs,AllocatedBytes";
    private const int Files = 1000;
    private const int Batch = 10;
    private const int Rounds = 6;

    public static int Run(bool includeSidecars = false)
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
                string song = Song(i);
                if (i % Batch == 0)
                {
                    string album = Path.GetDirectoryName(song)!;
                    Directory.CreateDirectory(album);
                    if (includeSidecars)
                        File.WriteAllBytes(Path.Combine(album, "cover.jpg"), []);
                }
                File.WriteAllBytes(song, first);
                if (includeSidecars)
                    File.WriteAllBytes(Path.ChangeExtension(song, ".lrc"), []);
            }

            Console.WriteLine(Header);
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

    public static void Rescan(string sourcePath, TextWriter output, bool retention = false)
    {
        var root = Directory.CreateTempSubdirectory("AppMus-Rescan-");
        string copy = Path.Combine(root.FullName, "snapshot.db");
        try
        {
            // Hanya salin database yang sudah ditutup. FileShare.Read mencegah penulis
            // membuka file di Windows selama penyalinan. SQLite hanya membuka salinannya.
            using (var source = File.OpenRead(sourcePath))
            {
                if (source.Length == 0 || File.Exists(sourcePath + "-wal") || File.Exists(sourcePath + "-journal"))
                    throw new InvalidOperationException("Database kosong atau masih memiliki jurnal. Tutup AppMus lewat Exit.");
                using var target = File.Create(copy);
                source.CopyTo(target);
            }

            var database = new LibraryDatabase(copy);
            var expected = database.GetFileStamps();
            if (expected.Count == 0 || expected.Count != database.CountTracks())
                throw new InvalidOperationException("Library kosong atau terdapat path ganda.");

            // Validasi memakai cara lama, terpisah dari pengukuran. Simpan CSV hanya bila
            // semua putaran sukses dan isi folder tetap sama sampai akhir.
            var folders = database.GetFolders();
            CheckFiles(folders, expected);
            var scanner = new LibraryScanner(database);
            using var csv = new StringWriter(CultureInfo.InvariantCulture);
            if (retention)
            {
                ScanRetention.Measure(scanner, expected.Count, csv);
            }
            else
            {
                csv.WriteLine(Header);
                for (int round = 0; round < Rounds; round++)
                    Measure(scanner, round, "unchanged", 0, 0, 0, expected.Count, csv);
            }
            CheckFiles(folders, expected);
            output.Write(csv.ToString());
        }
        finally
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy }.ToString());
            SqliteConnection.ClearPool(connection);
            root.Delete(recursive: true);
        }
    }

    private static void CheckFiles(IReadOnlyList<string> folders, Dictionary<string, FileStamp> expected)
    {
        var remaining = new HashSet<string>(expected.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder))
                throw new InvalidOperationException("Ada folder library yang tidak tersedia.");
            foreach (string path in AudioFiles.InFolder(folder))
            {
                if (!remaining.Remove(path) || FileStamp.From(new FileInfo(path)) != expected[path])
                    throw new InvalidOperationException("Ada file baru atau berubah. Perbarui library sebelum pengukuran.");
            }
        }
        if (remaining.Count != 0)
            throw new InvalidOperationException("Sebagian file dalam database tidak ditemukan di disk.");
    }

    private static void Measure(LibraryScanner scanner, int round, string phase, int added, int updated,
        int removed, int unchanged, TextWriter? output = null)
    {
        // Pembacaan tag memakai beberapa thread. Hitung alokasi managed seluruh proses.
        long start = GC.GetTotalAllocatedBytes(precise: true);
        var result = scanner.Scan(out var times);
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - start;
        if ((result.Added, result.Updated, result.Removed, result.Unchanged) != (added, updated, removed, unchanged)
            || result.Errors.Count != 0 || result.UnavailableFolders.Count != 0)
            throw new InvalidOperationException($"Putaran {round} ({phase}): hasil scan tidak sesuai. {result}");

        (output ?? Console.Out).WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{round},{phase},{result.Added},{result.Updated},{result.Removed},{result.Unchanged}," +
            $"{times.Preparation.TotalMilliseconds:F3},{times.FindingFiles.TotalMilliseconds:F3}," +
            $"{times.ReadingTags.TotalMilliseconds:F3},{times.Saving.TotalMilliseconds:F3}," +
            $"{result.Elapsed.TotalMilliseconds:F3},{allocated}"));
    }
}
