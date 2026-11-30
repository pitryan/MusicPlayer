using System.Text;
using System.Text.Json;

namespace MusicPlayer.Library;

/// <summary>Kemajuan <see cref="LibraryOrganizer.Apply"/>: lagu ke berapa, dan nama file-nya.</summary>
public readonly record struct OrganizeProgress(int Done, int Total, string FileName);

/// <summary>Hasil <see cref="LibraryOrganizer.Apply"/>.</summary>
/// <param name="Moved">Pasangan path lama dan path baru lagu yang berhasil dipindah (database sudah diperbarui).</param>
/// <param name="Failed">Lagu yang tidak dipindah, dengan alasannya. File-nya tetap di tempat lamanya.</param>
/// <param name="LyricsLeft">File .lrc yang tidak ikut pindah karena tempat barunya sudah berisi file lain.</param>
public sealed record OrganizeResult(
    IReadOnlyList<(string Old, string New)> Moved,
    IReadOnlyList<(string Path, string Error)> Failed,
    IReadOnlyList<string> LyricsLeft,
    int FoldersRemoved,
    bool Cancelled);

public static partial class LibraryOrganizer
{
    /// <summary>Banyaknya lagu yang dipindah sebelum database diperbarui sekaligus.</summary>
    private const int BatchSize = 25;

    // Gambar album (cover.jpg, folder.jpg) yang ikut pindah kalau semua lagu di folder itu pindah ke satu folder yang sama
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif" };

    // File buatan Windows yang tidak menghalangi folder kosong dihapus
    private static readonly HashSet<string> DisposableFiles = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "desktop.ini" };

    // Satu Apply dalam satu waktu: jurnalnya satu file untuk seluruh aplikasi
    private static int _applying;

    /// <summary>
    /// Membaca tag ALBUMARTISTS dan MUSICBRAINZ_ALBUMARTISTID dari file (bukan dari database, yang tidak menyimpannya).
    /// File yang tidak terbaca dikembalikan apa adanya.
    /// </summary>
    public static OrganizeTrack WithArtistTags(OrganizeTrack track)
    {
        try
        {
            var values = TagEditor.ReadFields(track.FilePath, [AlbumArtistsField, TagFields.Get("musicbrainz_albumartistid")]);
            return track with
            {
                AlbumArtists = values.GetValueOrDefault(AlbumArtistsField.Key) ?? [],
                AlbumArtistIds = values.GetValueOrDefault("musicbrainz_albumartistid") ?? [],
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return track;
        }
    }

    /// <summary>Tag ALBUMARTISTS dari Picard: satu nilai per album artist, dengan nama penyimpanan Picard.</summary>
    private static readonly TagField AlbumArtistsField =
        new("albumartists", "Album Artists", TagGroup.Details, "ALBUMARTISTS", "TXXX:ALBUMARTISTS", "----:ALBUMARTISTS", MultiValue: true);

    /// <summary>
    /// Memindah lagu-lagu ini (beserta .lrc-nya) ke tempat barunya, tanpa pernah menimpa file, lalu memperbarui database.
    /// Setiap pemindahan dicatat di <paramref name="journalPath"/> sebelum dan sesudahnya (langsung ke disk), dan database
    /// mencatat sampai pemindahan ke berapa yang sudah diterapkan, jadi kalau aplikasi tertutup atau ada error di tengah
    /// jalan, <see cref="Recover"/> menerapkan sisanya tepat sekali, dengan urutan yang sama. Lagu yang tempatnya ditempati
    /// lagu lain yang juga pindah dicoba lagi setelah tempat itu kosong. Setelah selesai (juga kalau dibatalkan), folder lama
    /// yang kosong dihapus, sampai folder library-nya. Lagu di luar folder library, atau yang pindah ke folder library lain,
    /// tidak disentuh.
    /// </summary>
    /// <exception cref="InvalidOperationException">Apply lain sedang berjalan, atau pemindahan sebelumnya belum bisa diselesaikan
    /// (misalnya drive library-nya sedang tidak tersambung).</exception>
    public static OrganizeResult Apply(IReadOnlyList<OrganizeMove> moves, IReadOnlyList<string> libraryFolders, LibraryDatabase database,
        string journalPath, IProgress<OrganizeProgress>? progress, CancellationToken cancellation, Func<DateTime>? clock = null)
    {
        if (Interlocked.Exchange(ref _applying, 1) == 1)
            throw new InvalidOperationException("Organize Files is already running.");
        try
        {
            return ApplyAlone(moves, libraryFolders, database, journalPath, progress, cancellation, clock ?? (() => DateTime.UtcNow));
        }
        finally
        {
            Volatile.Write(ref _applying, 0);
        }
    }

    private static OrganizeResult ApplyAlone(IReadOnlyList<OrganizeMove> moves, IReadOnlyList<string> libraryFolders,
        LibraryDatabase database, string journalPath, IProgress<OrganizeProgress>? progress, CancellationToken cancellation,
        Func<DateTime> clock)
    {
        Recover(journalPath, database, clock);
        if (File.Exists(journalPath))
            throw new InvalidOperationException(
                "An earlier Organize Files run couldn't be finished yet. Connect the drive with your music and try again.");

        var folders = libraryFolders.Select(LibraryPaths.NormalizeFolder).ToList();
        var failed = new List<(string Path, string Error)>();
        var pending = new List<OrganizeMove>();
        foreach (var move in moves.DistinctBy(m => m.Source, StringComparer.OrdinalIgnoreCase))
        {
            if (Validate(move, folders) is { } problem)
                failed.Add((move.Source, problem));
            else
                pending.Add(move);
        }

        string run = Guid.NewGuid().ToString("N");
        var moved = new List<(string Old, string New)>();
        var batch = new List<(string Old, string New)>();
        var lyricsLeft = new List<string>();
        var retry = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool cancelled = false;
        try
        {
            using (var journal = Journal.Create(journalPath, run))
            {
                // Diulang selama masih ada yang berhasil: lagu yang tempatnya baru dikosongkan lagu lain bisa pindah di putaran berikutnya
                int total = pending.Count;
                bool progressMade = true;
                while (pending.Count > 0 && progressMade && !cancelled)
                {
                    progressMade = false;
                    var next = new List<OrganizeMove>();
                    foreach (var move in pending)
                    {
                        if (cancellation.IsCancellationRequested)
                        {
                            cancelled = true;
                            break;
                        }
                        progress?.Report(new OrganizeProgress(moved.Count + 1, total, Path.GetFileName(move.Target)));
                        switch (MoveOne(move, lyricsLeft, () => journal.Intend(move.Source, move.Target), out string? error))
                        {
                            case MoveOutcome.Moved:
                                journal.Done();
                                moved.Add((move.Source, move.Target));
                                batch.Add((move.Source, move.Target));
                                retry.Remove(move.Source);
                                progressMade = true;
                                if (batch.Count >= BatchSize)
                                {
                                    database.MoveFiles(batch, clock(), run, moved.Count);
                                    batch.Clear();
                                }
                                break;
                            case MoveOutcome.Wait:
                                retry[move.Source] = error!;
                                next.Add(move);
                                break;
                            default:
                                failed.Add((move.Source, error!));
                                break;
                        }
                    }
                    pending = cancelled ? [] : next;
                }
                failed.AddRange(pending.Select(m => (m.Source, retry.GetValueOrDefault(m.Source) ?? "Another file is already in its place.")));
                database.MoveFiles(batch, clock(), run, moved.Count);
                batch.Clear();
            }

            // Catatan di database baru dibuang kalau jurnalnya benar-benar terhapus: jurnal yang tertinggal (misalnya sedang
            // dibuka program lain) tidak boleh diterapkan lagi saat aplikasi dibuka lagi
            if (TryDelete(journalPath))
                database.ForgetOrganizeRun(run);
        }
        catch (Exception ex)
        {
            // Misalnya database terkunci: yang sudah pindah dicatat sekarang, sebelum scan berikutnya sempat melihatnya
            // sebagai lagu baru. Kalau itu juga gagal, jurnalnya tetap ada untuk saat aplikasi dibuka lagi.
            try
            {
                Recover(journalPath, database, clock);
            }
            catch (Exception)
            {
            }
            throw new OrganizeFailedException(ex.Message, moved.ToList(), ex);
        }

        int removed = CleanUp(moved, failed, folders);
        return new OrganizeResult(moved, failed, lyricsLeft, removed, cancelled);
    }

    /// <summary>
    /// Menyelesaikan Apply yang terputus (aplikasi tertutup atau error di tengah jalan): pemindahan yang tercatat selesai di
    /// jurnal tapi belum di database diterapkan ke database, dengan urutan yang sama (.lrc yang tertinggal ikut dipindah).
    /// Pemindahan terakhir yang belum tercatat selesai dicek di disk. Jurnalnya dihapus kalau semuanya sudah jelas; kalau
    /// drive library-nya sedang tidak tersambung, jurnalnya tetap ada untuk lain kali. Tidak melakukan apa-apa kalau tidak
    /// ada jurnal. Mengembalikan jumlah lagu yang dicatat.
    /// </summary>
    public static int Recover(string journalPath, LibraryDatabase database, Func<DateTime>? clock = null)
    {
        if (!File.Exists(journalPath))
            return 0;
        JournalContent? content;
        try
        {
            content = Journal.Read(journalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0; // tidak terbaca sekarang (misalnya sedang dipakai): dicoba lagi lain kali
        }
        if (content is null)
        {
            TryDelete(journalPath); // bukan jurnal yang bisa dibaca sama sekali
            return 0;
        }

        var done = content.Entries.Where(e => e.Done).Select(e => (e.Source, e.Target)).ToList();
        bool unresolved = false;
        (string Source, string Target)? interrupted = null;
        if (content.Entries.Count > 0 && content.Entries[^1] is { Done: false } last)
        {
            // Terputus di tengah pemindahan terakhir: hanya dicek di disk, dan hanya yang ini
            bool sameFile = string.Equals(last.Source, last.Target, StringComparison.OrdinalIgnoreCase);
            bool sourceThere = File.Exists(last.Source), targetThere = File.Exists(last.Target);
            if (sameFile ? string.Equals(ActualName(last.Target), Path.GetFileName(last.Target), StringComparison.Ordinal)
                         : !sourceThere && targetThere)
            {
                done.Add((last.Source, last.Target));
                interrupted = (last.Source, last.Target);
            }
            else if (!sourceThere && !targetThere && !Directory.Exists(Path.GetPathRoot(last.Source)))
                unresolved = true; // drive-nya tidak tersambung
        }

        int committed = Math.Min(database.GetOrganizeCommitted(content.Run), done.Count);
        var remaining = done.Skip(committed).ToList();

        // .lrc yang tertinggal (terputus antara lagu dan liriknya). Hanya untuk pemindahan terakhir: yang tercatat selesai
        // sudah membawa liriknya, dan di path lamanya bisa saja sudah ada lirik lagu lain (dua lagu berantai).
        if (interrupted is var (source, target) && !string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(target) && FindLyrics(source) is { } lyrics && !File.Exists(LyricsFor(target)))
            {
                try
                {
                    File.Move(lyrics, LyricsFor(target), overwrite: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Liriknya tertinggal di tempat lama, tidak hilang
                }
            }
        }
        database.MoveFiles(remaining, (clock ?? (() => DateTime.UtcNow))(), content.Run, done.Count);
        if (!unresolved && TryDelete(journalPath))
            database.ForgetOrganizeRun(content.Run);
        return remaining.Count;
    }

    /// <summary>
    /// Lagu dari Apply yang terputus yang belum bisa dipastikan (drive-nya tidak tersambung) setelah <see cref="Recover"/>,
    /// atau null kalau tidak ada. Selama ada, Apply menolak berjalan.
    /// </summary>
    public static string? UnfinishedSong(string journalPath)
    {
        try
        {
            if (!File.Exists(journalPath) || Journal.Read(journalPath) is not { } content || content.Entries.Count == 0)
                return null;
            var last = content.Entries[^1];
            return last.Done ? null : last.Source;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Melupakan Apply terputus yang tidak bisa diselesaikan (drive-nya tidak akan tersambung lagi): yang bisa dicatat
    /// dicatat dulu, lalu jurnalnya dihapus. Lagu yang belum pasti itu, kalau ternyata sudah pindah, terbaca sebagai lagu
    /// baru di scan berikutnya.
    /// </summary>
    public static void DiscardUnfinished(string journalPath, LibraryDatabase database)
    {
        Recover(journalPath, database);
        if (File.Exists(journalPath) && Journal.Read(journalPath) is { } content && TryDelete(journalPath))
            database.ForgetOrganizeRun(content.Run);
    }

    private enum MoveOutcome { Moved, Wait, Failed }

    /// <summary>Pemeriksaan sebelum apa pun dipindah: hanya di dalam satu folder library, dan ekstensinya tetap.</summary>
    private static string? Validate(OrganizeMove move, IReadOnlyList<string> folders)
    {
        string? folder = folders.Where(f => LibraryPaths.IsUnder(move.Source, f)).OrderByDescending(f => f.Length).FirstOrDefault();
        if (folder is null || !LibraryPaths.IsUnder(move.Target, folder)
            || folders.Any(f => f.Length > folder.Length && LibraryPaths.IsUnder(move.Target, f)))
            return "The new place isn't in the same library folder.";
        if (!string.Equals(Path.GetExtension(move.Source), Path.GetExtension(move.Target), StringComparison.OrdinalIgnoreCase)
            || !AudioFiles.IsAudioFile(move.Target))
            return "The new name has a different file type.";
        if (string.Equals(move.Source, move.Target, StringComparison.Ordinal))
            return "The song is already in its place.";
        return null;
    }

    /// <summary>File .lrc lagu ini, seperti dicari pemutar: nama yang sama, atau yang sama setelah dirapikan (nama dari Mac).</summary>
    private static string? FindLyrics(string audioPath) => LyricsFinder.FindLrcFile(audioPath);

    /// <param name="beforeMove">Dipanggil tepat sebelum file dipindah (setelah semua pemeriksaan): baris jurnalnya.</param>
    private static MoveOutcome MoveOne(OrganizeMove move, List<string> lyricsLeft, Action beforeMove, out string? error)
    {
        error = null;
        bool sameFile = string.Equals(move.Source, move.Target, StringComparison.OrdinalIgnoreCase);
        if (!File.Exists(move.Source))
        {
            error = "The file isn't there anymore.";
            return MoveOutcome.Failed;
        }
        if (!sameFile && File.Exists(move.Target))
        {
            error = "Another file is already in its place.";
            return MoveOutcome.Wait;
        }

        // .lrc di tempat baru yang milik file lain: lagu ini tidak boleh mengambil liriknya, dan liriknya sendiri tidak menimpanya
        string? lyrics = FindLyrics(move.Source);
        string lyricsTarget = LyricsFor(move.Target);
        bool lyricsSameFile = lyrics is not null && string.Equals(lyrics, lyricsTarget, StringComparison.OrdinalIgnoreCase);
        if (!lyricsSameFile && File.Exists(lyricsTarget))
        {
            error = "A lyrics file with the new name already belongs to another file.";
            return MoveOutcome.Wait;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(move.Target)!);
            beforeMove();
            File.Move(move.Source, move.Target, overwrite: false);
        }
        catch (IOException) when (File.Exists(move.Target) && !sameFile)
        {
            error = "Another file is already in its place.";
            return MoveOutcome.Wait;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return MoveOutcome.Failed;
        }

        if (lyrics is not null && !string.Equals(lyrics, lyricsTarget, StringComparison.Ordinal))
        {
            try
            {
                if (lyricsSameFile || !File.Exists(lyricsTarget))
                    File.Move(lyrics, lyricsTarget, overwrite: false);
                else
                    lyricsLeft.Add(lyrics);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lyricsLeft.Add(lyrics); // lagunya sudah pindah; liriknya tertinggal, tidak hilang
            }
        }
        return MoveOutcome.Moved;
    }

    /// <summary>
    /// Folder lama yang tidak berisi lagu lagi: gambar album ikut pindah kalau semua lagunya pindah ke satu folder, lalu
    /// folder yang kosong dihapus sampai folder library-nya. Folder yang masih berisi file lain dibiarkan.
    /// </summary>
    private static int CleanUp(IReadOnlyList<(string Old, string New)> moved, IReadOnlyList<(string Path, string Error)> failed,
        IReadOnlyList<string> folders)
    {
        var stayed = new HashSet<string>(failed.Select(f => Path.GetDirectoryName(f.Path) ?? ""), StringComparer.OrdinalIgnoreCase);
        int removed = 0;
        foreach (var group in moved.GroupBy(m => Path.GetDirectoryName(m.Old) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            string folder = group.Key;
            try
            {
                if (!Directory.Exists(folder))
                    continue;
                var targets = group.Select(m => Path.GetDirectoryName(m.New) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                bool noSongsLeft = !Directory.EnumerateFiles(folder).Any(AudioFiles.IsAudioFile) && !Directory.EnumerateDirectories(folder).Any();
                if (noSongsLeft && !stayed.Contains(folder) && targets.Count == 1
                    && !string.Equals(targets[0], folder, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string image in Directory.EnumerateFiles(folder).Where(f => ImageExtensions.Contains(Path.GetExtension(f))))
                    {
                        string destination = Path.Combine(targets[0], Path.GetFileName(image));
                        if (!File.Exists(destination))
                            File.Move(image, destination, overwrite: false);
                    }
                }

                string? root = folders.Where(f => LibraryPaths.IsUnder(folder, f)).OrderByDescending(f => f.Length).FirstOrDefault();
                string? current = folder;
                while (root is not null && current is not null && current.Length + 1 > root.Length
                       && !string.Equals(current + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase)
                       && Directory.Exists(current))
                {
                    var entries = Directory.EnumerateFileSystemEntries(current).ToList();
                    if (entries.Any(e => !DisposableFiles.Contains(Path.GetFileName(e)) || Directory.Exists(e)))
                        break;
                    foreach (string junk in entries)
                    {
                        File.SetAttributes(junk, FileAttributes.Normal);
                        File.Delete(junk);
                    }
                    DeleteEmptyFolder(current);
                    removed++;
                    current = Path.GetDirectoryName(current);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Folder yang tidak bisa dibereskan dibiarkan; lagunya sudah pindah
            }
        }
        return removed;
    }

    /// <summary>
    /// Menghapus folder kosong (tidak rekursif). Folder yang baru saja dikosongkan sering dibuka sebentar oleh Windows
    /// (Explorer, pengindeks, antivirus), jadi dicoba beberapa kali sebelum menyerah.
    /// </summary>
    private static void DeleteEmptyFolder(string folder)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(folder);
                return;
            }
            catch (IOException) when (attempt < 5 && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Thread.Sleep(200 * attempt);
            }
        }
    }

    /// <summary>Nama file seperti tersimpan di disk (huruf besar-kecilnya), atau null kalau tidak ada.</summary>
    private static string? ActualName(string path)
    {
        try
        {
            string? folder = Path.GetDirectoryName(path);
            return folder is null ? null : Directory.EnumerateFiles(folder, Path.GetFileName(path)).Select(Path.GetFileName).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>False kalau file-nya masih ada setelah dicoba dihapus.</summary>
    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return !File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed record JournalEntry(string Source, string Target, bool Done);

    private sealed record JournalContent(string Run, IReadOnlyList<JournalEntry> Entries);

    /// <summary>
    /// Jurnal Apply: satu baris JSON per langkah, langsung ditulis ke disk (WriteThrough). Baris pertama berisi id-nya,
    /// lalu untuk setiap lagu satu baris "akan dipindah" (path lama dan baru) dan, setelah lagu dan .lrc-nya pindah, satu
    /// baris "selesai". Baris terakhir yang terpotong (listrik mati di tengah penulisan) diabaikan.
    /// </summary>
    private sealed class Journal : IDisposable
    {
        private readonly FileStream _stream;

        private Journal(FileStream stream) => _stream = stream;

        public static Journal Create(string path, string run)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            var journal = new Journal(stream);
            journal.Write(new Dictionary<string, object> { ["version"] = 2, ["run"] = run });
            return journal;
        }

        public void Intend(string source, string target) =>
            Write(new Dictionary<string, object> { ["source"] = source, ["target"] = target });

        public void Done() => Write(new Dictionary<string, object> { ["done"] = true });

        private void Write(Dictionary<string, object> line)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(line) + "\n");
            _stream.Write(bytes);
            _stream.Flush(flushToDisk: true);
        }

        public void Dispose() => _stream.Dispose();

        /// <summary>Isi jurnal, atau null kalau baris pertamanya bukan jurnal versi ini.</summary>
        public static JournalContent? Read(string path)
        {
            string[] lines;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);

            try
            {
                return Parse(lines);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException)
            {
                return null; // nilai yang tidak sesuai bentuknya: bukan jurnal yang bisa dipakai
            }
        }

        private static JournalContent? Parse(string[] lines)
        {
            string? run = null;
            var entries = new List<JournalEntry>();
            for (int i = 0; i < lines.Length; i++)
            {
                JsonElement line;
                try
                {
                    using var json = JsonDocument.Parse(lines[i]);
                    line = json.RootElement.Clone();
                }
                catch (JsonException) when (i == lines.Length - 1 && i > 0)
                {
                    break; // baris terakhir yang terpotong
                }
                catch (JsonException)
                {
                    return null;
                }

                if (i == 0)
                {
                    if (!line.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number
                        || version.GetInt32() != 2 || !line.TryGetProperty("run", out var id) || id.GetString() is not { Length: > 0 } runId)
                        return null;
                    run = runId;
                }
                else if (line.TryGetProperty("done", out _))
                {
                    if (entries.Count > 0 && !entries[^1].Done)
                        entries[^1] = entries[^1] with { Done = true };
                }
                else if (line.TryGetProperty("source", out var source) && line.TryGetProperty("target", out var target)
                         && source.GetString() is { } from && target.GetString() is { } to)
                {
                    entries.Add(new JournalEntry(from, to, false));
                }
            }
            return run is null ? null : new JournalContent(run, entries);
        }
    }
}

/// <summary>
/// Apply berhenti karena error. <see cref="Moved"/> berisi lagu yang sudah pindah sebelum itu (dicatat di database oleh
/// Recover kalau bisa, atau saat aplikasi dibuka lagi), supaya antrean pemutar bisa memakai path barunya.
/// </summary>
public sealed class OrganizeFailedException(string message, IReadOnlyList<(string Old, string New)> moved, Exception inner)
    : Exception(message, inner)
{
    public IReadOnlyList<(string Old, string New)> Moved { get; } = moved;
}
