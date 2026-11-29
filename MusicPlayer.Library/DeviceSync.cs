using System.Text;

namespace MusicPlayer.Library;

/// <summary>Keadaan satu lagu library terhadap perangkat.</summary>
public enum DeviceSongStatus
{
    /// <summary>Di perangkat, sama dengan versi PC, di path PC-nya.</summary>
    Synced,

    /// <summary>Di perangkat, tapi berbeda: lagu di PC berubah sejak disalin, versi lain, atau path-nya berbeda.</summary>
    NeedsUpdate,

    /// <summary>Belum ada di perangkat.</summary>
    PcOnly,

    /// <summary>Belum ada di perangkat, dan tempat salinannya sudah berisi file lain (tidak pernah ditimpa).</summary>
    Conflict,
}

/// <summary>Satu lagu library dan keadaannya: <paramref name="DevicePath"/> adalah file-nya di perangkat sekarang (null kalau belum
/// ada), <paramref name="Target"/> adalah tempatnya menurut struktur folder PC.</summary>
public sealed record DeviceSongState(Track Track, DeviceSongStatus Status, string? DevicePath, string Target);

/// <summary>Lagu di perangkat yang tidak ada di library, dengan path relatif terhadap root perangkat dan tag-nya.</summary>
public sealed record DeviceOnlyFile(string RelativePath, DeviceFile File);

/// <summary>Perbandingan seluruh library dengan isi perangkat.</summary>
public sealed record DeviceSyncState(
    string Root,
    DeviceManifest Manifest,
    IReadOnlyList<DeviceSongState> Songs,
    IReadOnlyList<DeviceOnlyFile> DeviceOnly,
    IReadOnlyList<DeviceCopyItem> NewLyrics);

/// <summary>Hasil <see cref="DeviceSync.SendAsync"/>.</summary>
public sealed record DeviceSendResult(int Copied, int Removed, IReadOnlyList<string> Skipped);

/// <summary>Satu lagu dari perangkat yang disalin ke library.</summary>
public sealed record DeviceImportItem(string Source, string Destination, long Size);

/// <summary>
/// Rencana menyalin lagu dari perangkat ke library: <see cref="Unmapped"/> berisi lagu yang folder teratasnya tidak sama dengan
/// nama folder library mana pun (misalnya "NIKI\…"), yang butuh folder tujuan pilihan pengguna; <see cref="Conflicts"/> berisi
/// tujuan yang sudah berisi file (tidak ditimpa).
/// </summary>
public sealed record DeviceImportPlan(
    IReadOnlyList<DeviceImportItem> Items,
    IReadOnlyList<DeviceOnlyFile> Unmapped,
    IReadOnlyList<string> Conflicts);

/// <summary>
/// Sync seluruh library dengan pemutar portabel atau kartu SD, di atas <see cref="DeviceCopy"/>: membandingkan keduanya,
/// mengirim lagu yang belum ada atau berbeda (versi PC menggantikan versi perangkat, di path PC-nya), dan menyalin lagu yang
/// hanya ada di perangkat ke library. File di library tidak pernah diubah atau ditimpa; di perangkat, hanya file yang jelas
/// pasangan sebuah lagu library yang diganti atau dihapus, dan hanya setelah versi barunya tersalin dan terverifikasi.
/// </summary>
public static class DeviceSync
{
    /// <summary>Banyaknya lagu per batch: catatan sync disimpan dan file lama dihapus setiap batch, jadi perangkat yang terputus
    /// hanya mengulang satu batch.</summary>
    public const int BatchSize = 25;

    /// <summary>
    /// Membandingkan seluruh library dengan perangkat (<paramref name="manifest"/> sudah dibaca dengan RefreshIndex). Lagu yang
    /// identik di tempatnya dicatat sebagai salinan di <paramref name="manifest"/>, seperti DeviceCopy.Plan.
    /// </summary>
    public static DeviceSyncState Analyze(IReadOnlyList<Track> library, IReadOnlyList<string> libraryFolders, string root,
        DeviceManifest manifest)
    {
        root = LibraryPaths.NormalizeFolder(root);
        var available = library.Where(t => File.Exists(t.FilePath)).ToList();
        var plan = DeviceCopy.Plan(available, libraryFolders, root, manifest);
        var copies = plan.ToCopy.Where(i => i.IsSong).ToDictionary(i => i.Source, StringComparer.OrdinalIgnoreCase);

        var songs = new List<DeviceSongState>();
        var onDevice = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in plan.Playlist)
        {
            var track = entry.Track;
            string target = DeviceCopy.DestinationFor(track.FilePath, libraryFolders, root);
            if (copies.TryGetValue(track.FilePath, out var item))
            {
                // Salinan tercatat yang lagu PC-nya berubah: diganti di tempatnya. Selain itu lagu baru.
                bool tracked = item.Overwrite;
                songs.Add(new DeviceSongState(track, tracked ? DeviceSongStatus.NeedsUpdate : DeviceSongStatus.PcOnly,
                    tracked ? item.Destination : null, target));
                if (tracked)
                    onDevice.Add(item.Destination);
                continue;
            }

            onDevice.Add(entry.DevicePath);
            bool libraryOnDevice = LibraryPaths.IsUnder(track.FilePath, root);
            bool synced = libraryOnDevice
                || (string.Equals(entry.DevicePath, target, StringComparison.OrdinalIgnoreCase)
                    && manifest.Copies.TryGetValue(target[root.Length..], out var record)
                    && string.Equals(record.Source, track.FilePath, StringComparison.OrdinalIgnoreCase));
            songs.Add(new DeviceSongState(track, synced ? DeviceSongStatus.Synced : DeviceSongStatus.NeedsUpdate,
                entry.DevicePath, libraryOnDevice ? track.FilePath : target));
        }

        // Tidak ada di daftar putar rencana: tempat salinannya sudah berisi file lain
        var listed = new HashSet<string>(plan.Playlist.Select(p => p.Track.FilePath), StringComparer.OrdinalIgnoreCase);
        foreach (var track in available.Where(t => !listed.Contains(t.FilePath)))
            songs.Add(new DeviceSongState(track, DeviceSongStatus.Conflict, null, DeviceCopy.DestinationFor(track.FilePath, libraryFolders, root)));

        // File .lrc baru di PC untuk lagu yang sudah ada di perangkat: cukup .lrc-nya yang dikirim, bukan lagunya
        var songLyrics = new HashSet<string>(copies.Values.Select(i => Path.ChangeExtension(i.Destination, ".lrc")), StringComparer.OrdinalIgnoreCase);
        var newLyrics = plan.ToCopy.Where(i => !i.IsSong && !songLyrics.Contains(i.Destination)).ToList();

        var deviceOnly = manifest.Files
            .Where(f => !onDevice.Contains(root + f.Key))
            .Select(f => new DeviceOnlyFile(f.Key, f.Value))
            .OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new DeviceSyncState(root, manifest, songs, deviceOnly, newLyrics);
    }

    /// <summary>
    /// Mengirim lagu-lagu ini (dari <see cref="Analyze"/>, berstatus PcOnly atau NeedsUpdate) ke path PC-nya di perangkat, per
    /// batch: disalin (dengan cover yang dikecilkan kalau <paramref name="shrinkCover"/> diisi), catatan sync disimpan, salinan
    /// diverifikasi, lalu file lamanya yang berada di path lain dihapus. Playlist .m3u di perangkat yang menunjuk ke path lama
    /// diperbarui di akhir. Tempat yang sudah berisi file lain (bukan pasangan lagu itu) dilewati.
    /// </summary>
    /// <param name="includeNewLyrics">Kirim juga <see cref="DeviceSyncState.NewLyrics"/> (file .lrc baru untuk lagu yang sudah ada).</param>
    public static async Task<DeviceSendResult> SendAsync(DeviceSyncState state, IReadOnlyList<DeviceSongState> songs,
        Func<byte[], Task<byte[]?>>? shrinkCover, IProgress<DeviceCopyProgress>? progress, CancellationToken cancellation,
        bool includeNewLyrics = false)
    {
        string root = state.Root;
        var manifest = state.Manifest;
        var work = new List<(DeviceSongState Song, List<DeviceCopyItem> Items)>();
        var skipped = new List<string>();
        foreach (var song in songs.Where(s => s.Status is DeviceSongStatus.PcOnly or DeviceSongStatus.NeedsUpdate))
        {
            string target = song.Target;
            bool inPlace = song.DevicePath is { } current && string.Equals(current, target, StringComparison.OrdinalIgnoreCase);
            bool ours = manifest.Copies.TryGetValue(target[root.Length..], out var record)
                        && string.Equals(record.Source, song.Track.FilePath, StringComparison.OrdinalIgnoreCase);
            bool overwrite = inPlace || ours;
            if ((!overwrite && File.Exists(target)) || LibraryPaths.IsUnder(song.Track.FilePath, root))
            {
                skipped.Add(target);
                continue;
            }

            var items = new List<DeviceCopyItem> { new(song.Track.FilePath, target, new FileInfo(song.Track.FilePath).Length, IsSong: true, overwrite) };
            string lyrics = Path.ChangeExtension(song.Track.FilePath, ".lrc");
            string lyricsTarget = Path.ChangeExtension(target, ".lrc");
            bool lyricsOurs = overwrite || (song.DevicePath is { } old
                && string.Equals(Path.ChangeExtension(old, ".lrc"), lyricsTarget, StringComparison.OrdinalIgnoreCase));
            if (File.Exists(lyrics) && (!File.Exists(lyricsTarget) || lyricsOurs))
                items.Add(new DeviceCopyItem(lyrics, lyricsTarget, new FileInfo(lyrics).Length, IsSong: false, File.Exists(lyricsTarget)));
            work.Add((song, items));
        }

        // File .lrc baru untuk lagu yang sudah ada ikut dikirim di batch pertama
        var lyricsOnly = includeNewLyrics ? state.NewLyrics.ToList() : [];
        int totalFiles = work.Sum(w => w.Items.Count) + lyricsOnly.Count;
        long totalBytes = work.Sum(w => w.Items.Sum(i => i.Size)) + lyricsOnly.Sum(i => i.Size);
        if (lyricsOnly.Count > 0)
        {
            var lyricsPlan = new DeviceCopyPlan(root, lyricsOnly, [], 0, 0, 0, 0, []);
            try
            {
                await DeviceCopy.CopyAsync(lyricsPlan, manifest, null, progress is null ? null : new Relay<DeviceCopyProgress>(p =>
                    progress.Report(new DeviceCopyProgress(p.FileNumber, totalFiles, p.BytesDone, totalBytes, p.FileName))), cancellation)
                    .ConfigureAwait(false);
            }
            finally
            {
                TrySave(manifest, root);
            }
        }
        int filesBefore = lyricsOnly.Count, copied = 0;
        long bytesBefore = lyricsOnly.Sum(i => i.Size);
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var batch in work.Chunk(BatchSize))
        {
            var items = batch.SelectMany(b => b.Items).ToList();
            var plan = new DeviceCopyPlan(root, items, batch.Select(b => new DevicePlaylistEntry(b.Song.Track, b.Song.Target)).ToList(),
                0, batch.Length, 0, 0, []);
            int filesOffset = filesBefore;
            long bytesOffset = bytesBefore;
            var batchProgress = progress is null ? null : new Relay<DeviceCopyProgress>(p => progress.Report(
                new DeviceCopyProgress(p.FileNumber + filesOffset, totalFiles, p.BytesDone + bytesOffset, totalBytes, p.FileName)));
            try
            {
                await DeviceCopy.CopyAsync(plan, manifest, shrinkCover, batchProgress, cancellation).ConfigureAwait(false);
            }
            finally
            {
                TrySave(manifest, root);
            }

            foreach (var (song, _) in batch)
            {
                Verify(song.Track, song.Target);
                copied++;
                if (song.DevicePath is { } old && !string.Equals(old, song.Target, StringComparison.OrdinalIgnoreCase))
                {
                    DeleteOld(old, song.Target, root, manifest);
                    moved[old] = song.Target;
                }
            }
            TrySave(manifest, root);
            filesBefore += items.Count;
            bytesBefore += items.Sum(i => i.Size);
        }

        if (moved.Count > 0)
            UpdatePlaylists(root, moved);
        return new DeviceSendResult(copied, moved.Count, skipped);
    }

    /// <summary>
    /// Menyusun penyalinan lagu dari perangkat ke library, dengan struktur folder yang sama: lagu di "Japan\RADWIMPS\…" masuk ke
    /// folder library bernama "Japan". Lagu yang folder teratasnya tidak sama dengan nama folder library mana pun masuk ke
    /// <paramref name="otherFolder"/> dengan path lengkapnya ("NIKI\BUZZ\…" ke "D:\music\English\NIKI\BUZZ\…"), atau menjadi
    /// <see cref="DeviceImportPlan.Unmapped"/> kalau folder itu belum dipilih.
    /// </summary>
    public static DeviceImportPlan PlanImport(IReadOnlyList<DeviceOnlyFile> files, string root, IReadOnlyList<string> libraryFolders,
        string? otherFolder)
    {
        root = LibraryPaths.NormalizeFolder(root);
        var byName = libraryFolders
            .GroupBy(f => Path.GetFileName(Path.TrimEndingDirectorySeparator(f)), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var items = new List<DeviceImportItem>();
        var unmapped = new List<DeviceOnlyFile>();
        var conflicts = new List<string>();
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            string[] parts = file.RelativePath.Split(Path.DirectorySeparatorChar, 2);
            string? destination = parts.Length == 2 && byName.TryGetValue(parts[0], out string? folder)
                ? Path.Combine(folder, parts[1])
                : otherFolder is not null ? Path.Combine(otherFolder, file.RelativePath) : null;
            if (destination is null)
            {
                unmapped.Add(file);
                continue;
            }
            if (File.Exists(destination) || !destinations.Add(destination))
            {
                conflicts.Add(destination);
                continue;
            }
            items.Add(new DeviceImportItem(root + file.RelativePath, destination, file.File.Size));
        }
        return new DeviceImportPlan(items, unmapped, conflicts);
    }

    /// <summary>
    /// Menyalin lagu dari perangkat ke library (beserta .lrc bernama sama), lewat file sementara, tanpa menimpa apa pun. Setiap
    /// salinan dicatat sebagai pasangan lagu perangkat itu di catatan sync, jadi sync berikutnya tidak menganggapnya berbeda.
    /// Perangkat tidak diubah, kecuali catatan sync-nya. Library perlu di-scan sesudahnya.
    /// </summary>
    public static async Task<int> ImportAsync(DeviceSyncState state, DeviceImportPlan plan, IProgress<DeviceCopyProgress>? progress,
        CancellationToken cancellation)
    {
        long total = plan.Items.Sum(i => i.Size), done = 0;
        var buffer = new byte[1 << 20];
        int imported = 0;
        try
        {
            for (int i = 0; i < plan.Items.Count; i++)
            {
                var item = plan.Items[i];
                string name = Path.GetFileName(item.Source);
                progress?.Report(new DeviceCopyProgress(i + 1, plan.Items.Count, done, total, name));
                await CopyNewAsync(item.Source, item.Destination, cancellation, read =>
                {
                    done += read;
                    progress?.Report(new DeviceCopyProgress(i + 1, plan.Items.Count, done, total, name));
                }).ConfigureAwait(false);

                string lyrics = Path.ChangeExtension(item.Source, ".lrc");
                string lyricsDestination = Path.ChangeExtension(item.Destination, ".lrc");
                if (File.Exists(lyrics) && !File.Exists(lyricsDestination))
                    await CopyNewAsync(lyrics, lyricsDestination, cancellation, _ => { }).ConfigureAwait(false);

                var copy = new FileInfo(item.Destination);
                state.Manifest.Copies[item.Source[state.Root.Length..]] =
                    new DeviceCopyRecord(item.Destination, copy.Length, copy.LastWriteTimeUtc.Ticks);
                imported++;
            }
        }
        finally
        {
            TrySave(state.Manifest, state.Root);
        }
        return imported;

        async Task CopyNewAsync(string from, string to, CancellationToken ct, Action<int> onRead)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            string temporary = Path.ChangeExtension(to, DeviceCopy.TemporaryMarker + Path.GetExtension(to));
            try
            {
                await using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, useAsync: true))
                await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true))
                {
                    int read;
                    while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        onRead(read);
                    }
                }
                File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(from));
                File.Move(temporary, to, overwrite: false);
            }
            catch
            {
                DeviceCopy.TryDelete(temporary);
                throw;
            }
        }
    }

    /// <summary>Salinan harus berisi lagu yang sama dengan versi PC; kalau tidak, file lamanya tidak boleh dihapus.</summary>
    private static void Verify(Track track, string copyPath)
    {
        var copy = TagReader.Read(copyPath, FileStamp.From(new FileInfo(copyPath)), out string? error);
        if (error is not null || copy.Title != track.Title || copy.Artist != track.Artist || copy.Album != track.Album
            || copy.TrackNumber != track.TrackNumber || Math.Abs(copy.Duration.TotalSeconds - track.Duration.TotalSeconds) > 0.05)
            throw new IOException($"The copy of \"{Path.GetFileName(copyPath)}\" doesn't match the song on this PC, so its old version was kept.");
    }

    private static void DeleteOld(string old, string target, string root, DeviceManifest manifest)
    {
        if (File.Exists(old))
            File.Delete(old);
        string oldLyrics = Path.ChangeExtension(old, ".lrc");
        if (File.Exists(oldLyrics) && !string.Equals(oldLyrics, Path.ChangeExtension(target, ".lrc"), StringComparison.OrdinalIgnoreCase))
            File.Delete(oldLyrics);
        string relative = old[root.Length..];
        manifest.Files.Remove(relative);
        manifest.Copies.Remove(relative);

        // Folder yang jadi kosong ikut dihapus, sampai root perangkat
        string? folder = Path.GetDirectoryName(old);
        while (folder is not null && folder.Length > root.Length && Directory.Exists(folder)
               && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
            folder = Path.GetDirectoryName(folder);
        }
    }

    /// <summary>Baris playlist .m3u/.m3u8 di perangkat yang menunjuk ke path lama diganti dengan path barunya, dengan gaya yang sama.</summary>
    internal static void UpdatePlaylists(string root, IReadOnlyDictionary<string, string> moved)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (string list in Directory.EnumerateFiles(root, "*.m3u*", options))
        {
            try
            {
                byte[] raw = File.ReadAllBytes(list);
                bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                string text = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
                string folder = Path.GetDirectoryName(list)!;
                int changed = 0;
                var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Select(line =>
                {
                    if (line.Length == 0 || line.StartsWith('#'))
                        return line;
                    string full;
                    try
                    {
                        full = Path.GetFullPath(Path.Combine(folder, line.Replace('/', '\\')));
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        return line;
                    }
                    if (!moved.TryGetValue(full, out string? target))
                        return line;
                    changed++;
                    return Path.IsPathRooted(line) && !line.Contains('/') ? target : Path.GetRelativePath(folder, target).Replace('\\', '/');
                }).ToList();
                if (changed > 0)
                    File.WriteAllText(list, string.Join("\r\n", lines), new UTF8Encoding(bom));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Playlist yang tidak bisa diperbarui dibiarkan; lagu-lagunya sendiri sudah tersalin
            }
        }
    }

    private static void TrySave(DeviceManifest manifest, string root)
    {
        try
        {
            manifest.Save(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Perangkat terputus: lain kali isinya dibaca ulang
        }
    }

    /// <summary>IProgress yang langsung meneruskan laporannya (tanpa SynchronizationContext).</summary>
    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
