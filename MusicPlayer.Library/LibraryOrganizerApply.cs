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
    /// Memindah lagu-lagu ini (beserta .lrc bernama sama) ke tempat barunya, tanpa pernah menimpa file, lalu memperbarui
    /// database. Semua langkah dicatat dulu di <paramref name="journalPath"/>, jadi kalau aplikasi tertutup di tengah jalan,
    /// <see cref="Recover"/> menyelesaikan pembaruan database untuk file yang sudah pindah. Lagu yang tempatnya ditempati
    /// lagu lain yang juga pindah dicoba lagi setelah tempat itu kosong. Setelah selesai (juga kalau dibatalkan), folder lama
    /// yang kosong dihapus, sampai folder library-nya. Lagu di luar folder library, atau yang pindah ke folder library lain,
    /// tidak disentuh.
    /// </summary>
    public static OrganizeResult Apply(IReadOnlyList<OrganizeMove> moves, IReadOnlyList<string> libraryFolders, LibraryDatabase database,
        string journalPath, IProgress<OrganizeProgress>? progress, CancellationToken cancellation, Func<DateTime>? clock = null)
    {
        clock ??= () => DateTime.UtcNow;
        Recover(journalPath, database, clock);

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

        WriteJournal(journalPath, pending);
        var moved = new List<(string Old, string New)>();
        var batch = new List<(string Old, string New)>();
        var lyricsLeft = new List<string>();
        var retry = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool cancelled = false;

        // Kalau ada error (misalnya database terkunci), jurnalnya tetap ada: Recover menyelesaikan pembaruan database untuk
        // file yang sudah pindah, saat aplikasi dibuka lagi atau sebelum Apply berikutnya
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
                    switch (MoveOne(move, lyricsLeft, out string? error))
                    {
                        case MoveOutcome.Moved:
                            moved.Add((move.Source, move.Target));
                            batch.Add((move.Source, move.Target));
                            retry.Remove(move.Source);
                            progressMade = true;
                            if (batch.Count >= BatchSize)
                            {
                                database.MoveFiles(batch, clock());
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

            database.MoveFiles(batch, clock());
            batch.Clear();
        }
        TryDelete(journalPath);

        int removed = CleanUp(moved, failed, folders);
        return new OrganizeResult(moved, failed, lyricsLeft, removed, cancelled);
    }

    /// <summary>
    /// Menyelesaikan rencana yang terputus (aplikasi tertutup atau error di tengah <see cref="Apply"/>): file yang sudah
    /// berada di tempat barunya dicatat di database (dan .lrc-nya ikut dipindah kalau masih tertinggal), lalu jurnalnya
    /// dihapus. Tidak melakukan apa-apa kalau tidak ada jurnal. Mengembalikan jumlah lagu yang dicatat.
    /// </summary>
    public static int Recover(string journalPath, LibraryDatabase database, Func<DateTime>? clock = null)
    {
        if (!File.Exists(journalPath))
            return 0;
        List<(string Source, string Target)> entries;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(journalPath));
            entries = json.RootElement.GetProperty("moves").EnumerateArray()
                .Select(e => (e.GetProperty("source").GetString()!, e.GetProperty("target").GetString()!))
                .ToList();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException)
        {
            TryDelete(journalPath); // jurnal yang tidak utuh: ditulis lewat file sementara, jadi ini bukan jurnal yang sedang dipakai
            return 0;
        }

        var done = new List<(string Old, string New)>();
        foreach (var (source, target) in entries)
        {
            bool sameFile = string.Equals(source, target, StringComparison.OrdinalIgnoreCase);
            if (!File.Exists(target) || (!sameFile && File.Exists(source)))
                continue;
            if (sameFile && !string.Equals(ActualName(target), Path.GetFileName(target), StringComparison.Ordinal))
                continue; // ganti huruf besar-kecil yang belum terjadi
            done.Add((source, target));
            string lyrics = LyricsFor(source), lyricsTarget = LyricsFor(target);
            if (!sameFile && File.Exists(lyrics) && !File.Exists(lyricsTarget))
            {
                try
                {
                    File.Move(lyrics, lyricsTarget, overwrite: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Liriknya tertinggal di tempat lama, tidak hilang
                }
            }
        }
        database.MoveFiles(done, (clock ?? (() => DateTime.UtcNow))());
        TryDelete(journalPath);
        return done.Count;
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

    private static MoveOutcome MoveOne(OrganizeMove move, List<string> lyricsLeft, out string? error)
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

        string lyrics = LyricsFor(move.Source), lyricsTarget = LyricsFor(move.Target);
        bool lyricsSameFile = string.Equals(lyrics, lyricsTarget, StringComparison.OrdinalIgnoreCase);
        if (File.Exists(lyrics) && !lyricsSameFile && File.Exists(lyricsTarget))
        {
            error = "A lyrics file is already in its place.";
            return MoveOutcome.Wait;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(move.Target)!);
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

        if (File.Exists(lyrics))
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
                    Directory.Delete(current);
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

    private static void WriteJournal(string journalPath, IReadOnlyList<OrganizeMove> moves)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("moves");
            foreach (var move in moves)
            {
                writer.WriteStartObject();
                writer.WriteString("source", move.Source);
                writer.WriteString("target", move.Target);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(journalPath))!);
        string temporary = journalPath + ".tmp";
        File.WriteAllBytes(temporary, stream.ToArray());
        File.Move(temporary, journalPath, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
