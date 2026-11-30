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
public sealed record DeviceSongState(Track Track, DeviceSongStatus Status, string? DevicePath, string Target)
{
    /// <summary>
    /// Lagu ini dipindah atau diganti namanya di PC dan isinya sama dengan salinannya: <see cref="DeviceSync.SendAsync"/> cukup
    /// memindahkan salinan di <see cref="DevicePath"/> ke <see cref="Target"/>, tanpa menyalin ulang audionya.
    /// </summary>
    public bool Moved { get; init; }
}

/// <summary>Lagu di perangkat yang tidak ada di library, dengan path relatif terhadap root perangkat dan tag-nya.</summary>
public sealed record DeviceOnlyFile(string RelativePath, DeviceFile File);

/// <summary>Perbandingan seluruh library dengan isi perangkat.</summary>
public sealed record DeviceSyncState(
    string Root,
    DeviceManifest Manifest,
    IReadOnlyList<DeviceSongState> Songs,
    IReadOnlyList<DeviceOnlyFile> DeviceOnly,
    IReadOnlyList<DeviceCopyItem> NewLyrics)
{
    /// <summary>Folder library saat dibandingkan. File di folder library yang berada di perangkat itu sendiri tidak pernah ditulis.</summary>
    public IReadOnlyList<string> LibraryFolders { get; init; } = [];

    /// <summary>Riwayat pindah file library saat dibandingkan (path lama → path sekarang).</summary>
    public IReadOnlyDictionary<string, string> MovedOnPc { get; init; } = new Dictionary<string, string>();
}

/// <summary>Hasil <see cref="DeviceSync.SendAsync"/>.</summary>
public sealed record DeviceSendResult(int Copied, int Removed, IReadOnlyList<string> Skipped)
{
    /// <summary>Lagu yang salinannya tidak cocok dengan file PC-nya: tidak dipasang, dan dicoba lagi lain kali.</summary>
    public IReadOnlyList<string> Rejected { get; init; } = [];

    /// <summary>Lagu yang dipindah atau diganti namanya di perangkat, mengikuti PC, tanpa disalin ulang.</summary>
    public int Moved { get; init; }
}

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
    /// identik di tempatnya dicatat sebagai salinan di <paramref name="manifest"/>, seperti DeviceCopy.Plan. Salinan tercatat yang
    /// lagu PC-nya tidak berubah dianggap sama walaupun tempatnya lain dari struktur PC (misalnya lagu yang disalin ke library dari
    /// perangkat ke folder pilihan pengguna). Lagu yang dipindah di PC (<paramref name="movedOnPc"/>, riwayat dari
    /// LibraryDatabase.GetPathMoves) berstatus NeedsUpdate dengan tempat barunya sebagai Target: salinannya dipindah
    /// (<see cref="DeviceSongState.Moved"/>), atau disalin ulang kalau lagunya juga berubah.
    /// </summary>
    public static DeviceSyncState Analyze(IReadOnlyList<Track> library, IReadOnlyList<string> libraryFolders, string root,
        DeviceManifest manifest, IReadOnlyDictionary<string, string>? movedOnPc = null)
    {
        root = LibraryPaths.NormalizeFolder(root);
        movedOnPc ??= new Dictionary<string, string>();
        var available = library.Where(t => File.Exists(t.FilePath)).ToList();
        var plan = DeviceCopy.Plan(available, libraryFolders, root, manifest, movedOnPc);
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
                    tracked ? item.Destination : null, tracked ? item.Destination : target));
                if (tracked)
                    onDevice.Add(item.Destination);
                continue;
            }

            onDevice.Add(entry.DevicePath);

            // Salinan lagu yang dipindah di PC: dipindah ke tempat barunya kalau isinya masih sama
            string relative = entry.DevicePath[root.Length..];
            if (plan.MovedCopies.Contains(relative) && manifest.Copies.TryGetValue(relative, out var movedRecord))
            {
                bool same = DeviceCopy.SameStamp(movedRecord, new FileInfo(track.FilePath));

                // Salinan yang memang tidak mengikuti struktur PC (lagu yang disalin ke library dari perangkat, ke folder
                // pilihan pengguna): tetap di tempatnya, seperti sebelum dipindah di PC
                string oldTarget = DeviceCopy.DestinationFor(movedRecord.Source, libraryFolders, root);
                bool chosenPlace = !string.Equals(entry.DevicePath, oldTarget, StringComparison.OrdinalIgnoreCase);
                if (same && (chosenPlace || string.Equals(entry.DevicePath, target, StringComparison.Ordinal)))
                {
                    // Sudah di tempat barunya (misalnya dipindah dua kali), atau di tempat pilihan pengguna: cukup catatannya
                    // yang diperbarui
                    manifest.Copies[relative] = movedRecord with { Source = track.FilePath };
                    songs.Add(new DeviceSongState(track, DeviceSongStatus.Synced, entry.DevicePath, chosenPlace ? entry.DevicePath : target));
                }
                else if (chosenPlace)
                {
                    // Lagunya juga berubah: diganti di tempatnya
                    songs.Add(new DeviceSongState(track, DeviceSongStatus.NeedsUpdate, entry.DevicePath, entry.DevicePath));
                }
                else
                {
                    songs.Add(new DeviceSongState(track, DeviceSongStatus.NeedsUpdate, entry.DevicePath, target) { Moved = same });
                }
                continue;
            }

            bool libraryOnDevice = LibraryPaths.IsUnder(track.FilePath, root)
                || libraryFolders.Any(f => LibraryPaths.IsUnder(entry.DevicePath, LibraryPaths.NormalizeFolder(f)));
            bool synced = libraryOnDevice
                || (manifest.Copies.TryGetValue(entry.DevicePath[root.Length..], out var record)
                    && string.Equals(record.Source, track.FilePath, StringComparison.OrdinalIgnoreCase)
                    && DeviceCopy.SameStamp(record, new FileInfo(track.FilePath)));
            songs.Add(new DeviceSongState(track, synced ? DeviceSongStatus.Synced : DeviceSongStatus.NeedsUpdate,
                entry.DevicePath, libraryOnDevice ? entry.DevicePath : target));
        }

        // Tidak ada di daftar putar rencana: tempat salinannya sudah berisi file lain
        var listed = new HashSet<string>(plan.Playlist.Select(p => p.Track.FilePath), StringComparer.OrdinalIgnoreCase);
        foreach (var track in available.Where(t => !listed.Contains(t.FilePath)))
            songs.Add(new DeviceSongState(track, DeviceSongStatus.Conflict, null, DeviceCopy.DestinationFor(track.FilePath, libraryFolders, root)));

        // File .lrc baru di PC untuk lagu yang sudah sama di perangkat: cukup .lrc-nya yang dikirim. Lirik lagu yang akan disalin
        // ulang ikut bersama lagunya (lihat SendAsync).
        var withSong = new HashSet<string>(songs
            .Where(s => s.Status != DeviceSongStatus.Synced)
            .SelectMany(s => new[] { s.DevicePath, s.Target })
            .OfType<string>()
            .Select(p => Path.ChangeExtension(p, ".lrc")), StringComparer.OrdinalIgnoreCase);
        var newLyrics = plan.ToCopy.Where(i => !i.IsSong && !withSong.Contains(i.Destination)).ToList();

        var deviceOnly = manifest.Files
            .Where(f => !onDevice.Contains(root + f.Key))
            .Select(f => new DeviceOnlyFile(f.Key, f.Value))
            .OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new DeviceSyncState(root, manifest, songs, deviceOnly, newLyrics) { LibraryFolders = libraryFolders, MovedOnPc = movedOnPc };
    }

    /// <summary>
    /// Mengirim lagu-lagu ini (dari <see cref="Analyze"/>, berstatus PcOnly atau NeedsUpdate) ke path PC-nya di perangkat, per
    /// batch: disalin (dengan cover yang dikecilkan kalau <paramref name="shrinkCover"/> diisi), catatan sync disimpan, salinan
    /// diverifikasi, file lamanya yang berada di path lain dihapus, dan playlist .m3u yang menunjuk ke path lama diperbarui.
    /// Kalau dibatalkan atau terputus di tengah batch, lagu yang sudah selesai tersalin tetap dibereskan dengan cara yang sama.
    /// Tempat yang sudah berisi file lain, dan file di folder library yang berada di perangkat itu sendiri, tidak pernah disentuh.
    /// </summary>
    /// <param name="includeNewLyrics">Kirim juga <see cref="DeviceSyncState.NewLyrics"/> (file .lrc baru untuk lagu yang sudah ada).</param>
    public static async Task<DeviceSendResult> SendAsync(DeviceSyncState state, IReadOnlyList<DeviceSongState> songs,
        Func<byte[], Task<byte[]?>>? shrinkCover, IProgress<DeviceCopyProgress>? progress, CancellationToken cancellation,
        bool includeNewLyrics = false)
    {
        string root = state.Root;
        var manifest = state.Manifest;
        var library = state.LibraryFolders.Select(LibraryPaths.NormalizeFolder).ToList();
        bool InLibrary(string path) => library.Any(f => LibraryPaths.IsUnder(path, f));

        var work = new List<(DeviceSongState Song, List<DeviceCopyItem> Items)>();
        var skipped = new List<string>();
        var moves = songs.Where(s => s is { Status: DeviceSongStatus.NeedsUpdate, Moved: true, DevicePath: not null }).ToList();
        foreach (var song in songs.Where(s => s.Status is DeviceSongStatus.PcOnly or DeviceSongStatus.NeedsUpdate && !s.Moved))
        {
            string target = song.Target;
            bool inPlace = song.DevicePath is { } current && string.Equals(current, target, StringComparison.OrdinalIgnoreCase);
            bool ours = manifest.Copies.TryGetValue(target[root.Length..], out var record)
                        && string.Equals(record.Source, song.Track.FilePath, StringComparison.OrdinalIgnoreCase);
            bool overwrite = inPlace || ours;
            if ((!overwrite && File.Exists(target)) || LibraryPaths.IsUnder(song.Track.FilePath, root)
                || InLibrary(target) || (song.DevicePath is { } oldPath && InLibrary(oldPath)))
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
                items.Add(new DeviceCopyItem(lyrics, lyricsTarget, new FileInfo(lyrics).Length, IsSong: false, Overwrite: true));
            work.Add((song, items));
        }

        // File .lrc baru untuk lagu yang sudah ada dikirim lebih dulu. Lirik lagu yang ikut disalin di sini tidak termasuk.
        var sending = new HashSet<string>(work.SelectMany(w => w.Items).Select(i => i.Destination), StringComparer.OrdinalIgnoreCase);
        var lyricsOnly = includeNewLyrics
            ? state.NewLyrics.Where(i => !sending.Contains(i.Destination) && !InLibrary(i.Destination)).ToList()
            : [];
        int totalFiles = work.Sum(w => w.Items.Count) + lyricsOnly.Count + moves.Count;
        long totalBytes = work.Sum(w => w.Items.Sum(i => i.Size)) + lyricsOnly.Sum(i => i.Size);

        // Lagu yang hanya dipindah di PC: salinannya cukup dipindah di perangkat, lebih dulu, karena cepat
        int movedCount = 0;
        if (moves.Count > 0)
        {
            var movedPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // Diulang selama masih ada yang berhasil: lagu yang tempat barunya baru dikosongkan lagu lain (dua lagu yang
                // bertukar urutan di PC) dicoba lagi
                var waiting = moves;
                bool progressMade = true;
                while (waiting.Count > 0 && progressMade)
                {
                    progressMade = false;
                    var next = new List<DeviceSongState>();
                    foreach (var song in waiting)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        progress?.Report(new DeviceCopyProgress(movedCount + 1, totalFiles, 0, totalBytes, Path.GetFileName(song.Target)));
                        if (MoveOnDevice(song, root, manifest, InLibrary, state.MovedOnPc))
                        {
                            movedPaths[song.DevicePath!] = song.Target;
                            movedCount++;
                            progressMade = true;
                            if (movedCount % BatchSize == 0)
                                TrySave(manifest, root);
                        }
                        else
                        {
                            next.Add(song);
                        }
                    }
                    waiting = next;
                }
                skipped.AddRange(waiting.Select(s => s.Target));
            }
            finally
            {
                TrySave(manifest, root);
                if (movedPaths.Count > 0)
                {
                    try
                    {
                        UpdatePlaylists(root, movedPaths);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Perangkat terputus: playlist yang belum diperbarui menunjuk ke path lama
                    }
                }
            }
        }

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

        int filesBefore = lyricsOnly.Count + moves.Count, copied = 0, removed = 0;
        var rejected = new List<string>();
        long bytesBefore = lyricsOnly.Sum(i => i.Size);
        foreach (var batch in work.Chunk(BatchSize))
        {
            var items = batch.SelectMany(b => b.Items).ToList();
            var plan = new DeviceCopyPlan(root, items, batch.Select(b => new DevicePlaylistEntry(b.Song.Track, b.Song.Target)).ToList(),
                0, batch.Length, 0, 0, []);
            int filesOffset = filesBefore;
            long bytesOffset = bytesBefore;
            var batchProgress = progress is null ? null : new Relay<DeviceCopyProgress>(p => progress.Report(
                new DeviceCopyProgress(p.FileNumber + filesOffset, totalFiles, p.BytesDone + bytesOffset, totalBytes, p.FileName)));
            bool failed = false;
            try
            {
                // Setiap salinan diverifikasi sebelum menggantikan apa pun di perangkat
                await DeviceCopy.CopyAsync(plan, manifest, shrinkCover, batchProgress, cancellation,
                    accept: (item, temporary) =>
                    {
                        if (Verify(item.Source, temporary))
                            return true;
                        rejected.Add(item.Destination);
                        return false;
                    }).ConfigureAwait(false);
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                // Juga kalau batch ini terputus: lagu yang sudah selesai tersalin dibereskan sekarang, supaya versi lamanya tidak
                // tertinggal sebagai duplikat dan playlist tidak menunjuk ke file yang sudah dihapus
                var (done, gone, error) = Finish(batch.Select(b => b.Song), root, manifest, state.MovedOnPc);
                copied += done;
                removed += gone;
                TrySave(manifest, root);
                // Error dari penyalinan sendiri (misalnya perangkat penuh) yang dilaporkan, bukan error susulan dari sini
                if (error is not null && !failed && !cancellation.IsCancellationRequested)
                    throw error;
            }
            filesBefore += items.Count;
            bytesBefore += items.Sum(i => i.Size);
        }

        return new DeviceSendResult(copied, removed, skipped) { Rejected = rejected, Moved = movedCount };
    }

    /// <summary>
    /// Memindah salinan lagu yang dipindah di PC ke tempat barunya di perangkat (beserta .lrc-nya), tanpa menyalin ulang.
    /// Hanya kalau salinan itu tercatat dari lagu ini, file-nya tidak berubah sejak dibaca, lagu PC-nya masih sama dengan saat
    /// disalin, dan tempat barunya kosong. False: tidak ada yang diubah.
    /// </summary>
    private static bool MoveOnDevice(DeviceSongState song, string root, DeviceManifest manifest, Func<string, bool> inLibrary,
        IReadOnlyDictionary<string, string> movedOnPc)
    {
        string old = song.DevicePath!, target = song.Target;
        if (!LibraryPaths.IsUnder(old, root) || !LibraryPaths.IsUnder(target, root) || inLibrary(old) || inLibrary(target)
            || LibraryPaths.IsUnder(song.Track.FilePath, root))
            return false;

        string oldRelative = old[root.Length..], newRelative = target[root.Length..];
        if (!manifest.Copies.TryGetValue(oldRelative, out var record) || !manifest.Files.TryGetValue(oldRelative, out var file)
            || !IsCopyOf(record, file, song.Track, movedOnPc) || !DeviceCopy.SameStamp(record, new FileInfo(song.Track.FilePath)))
            return false;

        var info = new FileInfo(old);
        bool sameFile = string.Equals(old, target, StringComparison.OrdinalIgnoreCase);
        if (!info.Exists || info.Length != file.Size || (!sameFile && File.Exists(target)))
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(old, target, overwrite: false);
        manifest.Files.Remove(oldRelative);
        manifest.Copies.Remove(oldRelative);
        manifest.Files[newRelative] = file;
        manifest.Copies[newRelative] = record with { Source = song.Track.FilePath };

        // Lirik ikut pindah, kecuali tempat barunya sudah berisi .lrc lain (dibiarkan, tidak ditimpa)
        string oldLyrics = Path.ChangeExtension(old, ".lrc"), newLyrics = Path.ChangeExtension(target, ".lrc");
        try
        {
            if (File.Exists(oldLyrics) && (sameFile || !File.Exists(newLyrics)))
                File.Move(oldLyrics, newLyrics, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Liriknya tertinggal di tempat lama; lagunya sudah pindah
        }

        if (!sameFile)
            RemoveEmptyFolders(Path.GetDirectoryName(old), root);
        return true;
    }

    /// <summary>Salinan ini tercatat dari lagu ini: dari path-nya sekarang, atau dari path lama yang sudah dipindah ke sana.</summary>
    private static bool IsCopyOf(DeviceCopyRecord record, DeviceFile copy, Track track, IReadOnlyDictionary<string, string> movedOnPc) =>
        string.Equals(DeviceCopy.CurrentSource(record, copy, movedOnPc), track.FilePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>Folder yang jadi kosong ikut dihapus, sampai root perangkat.</summary>
    private static void RemoveEmptyFolders(string? folder, string root)
    {
        // Folder yang tidak bisa dihapus (misalnya sedang dibuka Windows) dibiarkan: lagunya sudah beres, dan error di sini
        // tidak boleh menghentikan sync lagu berikutnya
        try
        {
            while (folder is not null && folder.Length > root.Length && Directory.Exists(folder)
                   && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
                folder = Path.GetDirectoryName(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Untuk lagu yang salinannya sudah selesai (tercatat dari versi PC sekarang): verifikasi, hapus versi lamanya di path lain,
    /// dan perbarui playlist. Lagu yang belum selesai dilewati. Error pertama dikembalikan, tidak dilempar, supaya pemanggil
    /// (sering di blok finally) tetap bisa menyimpan catatan sync.
    /// </summary>
    private static (int Done, int Removed, Exception? Error) Finish(IEnumerable<DeviceSongState> songs, string root, DeviceManifest manifest,
        IReadOnlyDictionary<string, string> movedOnPc)
    {
        int done = 0;
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Exception? error = null;
        foreach (var song in songs)
        {
            try
            {
                string relative = song.Target[root.Length..];
                if (!manifest.Copies.TryGetValue(relative, out var record)
                    || !string.Equals(record.Source, song.Track.FilePath, StringComparison.OrdinalIgnoreCase)
                    || !DeviceCopy.SameStamp(record, new FileInfo(song.Track.FilePath))
                    || !File.Exists(song.Target))
                    continue; // belum tersalin

                if (!Verify(song.Track.FilePath, song.Target))
                {
                    // Salinan yang tidak cocok tidak dianggap salinan: dikirim lagi lain kali, dan versi lamanya tetap ada. Salinan
                    // di tempat baru dibuang, supaya tidak dipakai sebagai lagu itu.
                    manifest.Copies.Remove(relative);
                    if (song.DevicePath is not { } existing || !string.Equals(existing, song.Target, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(song.Target);
                        manifest.Files.Remove(relative);
                    }
                    error ??= new IOException($"The copy of \"{Path.GetFileName(song.Target)}\" doesn't match the song on this PC. It'll be copied again next time.");
                    continue;
                }
                done++;

                if (song.DevicePath is { } old && !string.Equals(old, song.Target, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(old) && (IsCounterpart(song.Track, old, root, manifest) || IsMovedCopy(song.Track, old, root, manifest, movedOnPc)))
                {
                    DeleteOld(old, song.Target, root, manifest);
                    moved[old] = song.Target;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error ??= ex; // misalnya perangkat terputus
            }
        }

        if (moved.Count > 0)
        {
            try
            {
                UpdatePlaylists(root, moved);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error ??= ex;
            }
        }
        return (done, moved.Count, error);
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

    /// <summary>
    /// Salinan berisi lagu yang sama dengan file PC-nya: durasi dan sample rate sama, dan judulnya sama. Dibandingkan dengan file
    /// PC itu sendiri (bukan database), dan judul dirapikan dulu: tag MP3 yang ditulis ulang sebagai ID3v2.3 (cover yang
    /// dikecilkan) bisa sedikit berbeda penulisannya, misalnya nilai ganda "AC/DC".
    /// </summary>
    private static bool Verify(string sourcePath, string copyPath)
    {
        var source = TagReader.Read(sourcePath, FileStamp.From(new FileInfo(sourcePath)), out string? sourceError);

        // File yang tidak bisa dibaca TagLib (tag-nya juga tidak diubah) dibandingkan byte per byte
        if (sourceError is not null)
            return SameBytes(sourcePath, copyPath);

        var copy = TagReader.Read(copyPath, FileStamp.From(new FileInfo(copyPath)), out string? error);
        return error is null
               && Math.Abs(copy.Duration.TotalSeconds - source.Duration.TotalSeconds) <= 0.05
               && copy.SampleRate == source.SampleRate
               && DeviceCopy.NormalizeTitle(copy.Title) == DeviceCopy.NormalizeTitle(source.Title);
    }

    private static bool SameBytes(string a, string b)
    {
        var first = new FileInfo(a);
        var second = new FileInfo(b);
        if (first.Length != second.Length)
            return false;
        using var x = first.OpenRead();
        using var y = second.OpenRead();
        var bufferX = new byte[1 << 16];
        var bufferY = new byte[1 << 16];
        int read;
        while ((read = x.Read(bufferX)) > 0)
        {
            y.ReadExactly(bufferY, 0, read);
            if (!bufferX.AsSpan(0, read).SequenceEqual(bufferY.AsSpan(0, read)))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Pengaman sebelum menghapus versi lama: menurut tag-nya sendiri, file itu memang lagu ini, yaitu judul sama, durasi hampir
    /// sama, dan album yang sama (tidak kosong). Judul umum seperti "Intro" dari album lain, file tanpa tag, dan file yang tag-nya
    /// berbeda (misalnya diedit di PC) tidak dihapus: lebih baik tertinggal sebagai lagu "Only on Device" daripada salah hapus.
    /// </summary>
    private static bool IsCounterpart(Track track, string oldPath, string root, DeviceManifest manifest)
    {
        if (!manifest.Files.TryGetValue(oldPath[root.Length..], out var old))
            return false;
        string album = DeviceCopy.Normalize(track.Album);
        return DeviceCopy.IsSameSong(track, old, durationTolerance: 5)
               && album.Length > 0 && DeviceCopy.Normalize(old.Album) == album;
    }

    /// <summary>
    /// Salinan lama lagu yang dipindah di PC lalu diubah (misalnya tag-nya diedit, jadi disalin ulang ke tempat barunya):
    /// catatan sync menyebut file itu salinan dari path lama lagu ini, file itu tidak berubah sejak disalin (catatan salinan
    /// yang berubah ukurannya dibuang RefreshIndex), dan menurut tag-nya memang lagu ini (riwayat pindah hanya mencatat
    /// path, dan path lama bisa dipakai lagu lain setelahnya).
    /// </summary>
    private static bool IsMovedCopy(Track track, string oldPath, string root, DeviceManifest manifest,
        IReadOnlyDictionary<string, string> movedOnPc)
    {
        string relative = oldPath[root.Length..];
        return manifest.Copies.TryGetValue(relative, out var record)
               && manifest.Files.TryGetValue(relative, out var file)
               && !string.Equals(record.Source, track.FilePath, StringComparison.OrdinalIgnoreCase)
               && IsCopyOf(record, file, track, movedOnPc)
               && DeviceCopy.IsSameSong(track, file, durationTolerance: 5);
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

        RemoveEmptyFolders(Path.GetDirectoryName(old), root);
    }

    /// <summary>
    /// Baris playlist .m3u/.m3u8 di perangkat yang menunjuk ke path lama diganti dengan path barunya, dengan gaya yang sama
    /// (relatif dengan "/", atau path lengkap). Baris yang diawali "/" dibaca relatif terhadap root perangkat, seperti di pemutar
    /// portabel. Playlist yang bukan UTF-8 (misalnya Shift-JIS) tidak diubah, supaya teksnya tidak rusak. Ditulis lewat file
    /// sementara.
    /// </summary>
    internal static void UpdatePlaylists(string root, IReadOnlyDictionary<string, string> moved)
    {
        var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (string list in Directory.EnumerateFiles(root, "*.m3u*", options))
        {
            if (!list.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase) && !list.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                byte[] raw = File.ReadAllBytes(list);
                bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                string text;
                try
                {
                    text = strict.GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
                }
                catch (DecoderFallbackException)
                {
                    continue;
                }

                string folder = Path.GetDirectoryName(list)!;
                int changed = 0;
                const char Back = '\\';
                var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Select(line =>
                {
                    if (line.Length == 0 || line.StartsWith('#'))
                        return line;
                    bool fromRoot = (line[0] == '/' || line[0] == Back) && !line.StartsWith(@"\\", StringComparison.Ordinal);
                    string full;
                    try
                    {
                        string local = line.Replace('/', Back);
                        full = Path.GetFullPath(fromRoot ? Path.Combine(root, local.TrimStart(Back)) : Path.Combine(folder, local));
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        return line;
                    }
                    if (!moved.TryGetValue(full, out string? target))
                        return line;
                    changed++;
                    if (fromRoot)
                        return line[0] + target[root.Length..].Replace(Back, line[0]);
                    return Path.IsPathRooted(line) ? target : Path.GetRelativePath(folder, target).Replace(Back, '/');
                }).ToList();
                if (changed == 0)
                    continue;

                string temporary = list + ".tmp";
                try
                {
                    File.WriteAllText(temporary, string.Join("\r\n", lines), new UTF8Encoding(bom));
                    File.Move(temporary, list, overwrite: true);
                }
                catch
                {
                    DeviceCopy.TryDelete(temporary); // misalnya playlist yang read-only
                    throw;
                }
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
