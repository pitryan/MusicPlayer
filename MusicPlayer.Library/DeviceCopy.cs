using System.Text;
using System.Text.Json;

namespace MusicPlayer.Library;

/// <summary>
/// Satu file yang disalin ke perangkat: lagu, atau file .lrc di sebelahnya. <paramref name="Overwrite"/> hanya true untuk file
/// di perangkat yang memang milik aplikasi ini (salinan yang tercatat); file lain tidak pernah ditimpa.
/// </summary>
public sealed record DeviceCopyItem(string Source, string Destination, long Size, bool IsSong, bool Overwrite)
{
    internal string? SongPath { get; init; } // bagi .lrc yang dikirim tanpa audionya
    internal DeviceLyrics? Lyrics { get; init; }
}

/// <summary>Lagu playlist dan tempatnya di perangkat (sudah ada, atau tempat salinannya nanti), untuk file .m3u.</summary>
public sealed record DevicePlaylistEntry(Track Track, string DevicePath);

/// <summary>Hasil perbandingan playlist dengan isi perangkat: apa yang disalin, dan apa yang sudah ada.</summary>
public sealed record DeviceCopyPlan(
    string Root,
    IReadOnlyList<DeviceCopyItem> ToCopy,
    IReadOnlyList<DevicePlaylistEntry> Playlist,
    int SongsOnDevice,
    int SongsToCopy,
    int SongsChanged,
    int SongsMissing,
    IReadOnlyList<string> Conflicts)
{
    public long BytesToCopy => ToCopy.Sum(i => i.Size);

    /// <summary>
    /// Salinan di perangkat (path relatif) yang tercatat dari path PC lama sebuah lagu yang sudah dipindah di PC (Organize
    /// Files). Lagunya dianggap ada di sana; DeviceSync memindahkannya ke tempat barunya.
    /// </summary>
    public IReadOnlySet<string> MovedCopies { get; init; } = new HashSet<string>();
}

/// <summary>Kemajuan penyalinan: file ke berapa, byte yang sudah disalin, dan nama file yang sedang disalin.</summary>
public readonly record struct DeviceCopyProgress(int FileNumber, int FileCount, long BytesDone, long BytesTotal, string FileName);

/// <summary>
/// Catatan aplikasi ini di root perangkat (<see cref="FileName"/>): tag setiap lagu di perangkat, supaya isi perangkat tidak
/// perlu dibaca ulang setiap kali, dan file mana yang disalin dari lagu library mana, supaya lagu yang berubah di PC
/// (misalnya tag-nya diedit) disalin ulang walaupun salinannya sudah berbeda ukurannya (cover yang dikecilkan).
/// </summary>
public sealed class DeviceManifest
{
    public const string FileName = ".musicplayer-sync.json";

    /// <summary>Format catatan ini. 2: lagu di perangkat juga mencatat nomor track-nya.</summary>
    public const int CurrentVersion = 2;

    /// <remarks>Catatan tanpa nomor versi (versi 1) terbaca sebagai 0. Save selalu menulis <see cref="CurrentVersion"/>.</remarks>
    public int Version { get; set; }

    /// <summary>Lagu di perangkat, dengan path relatif terhadap root perangkat ("Japan\Artis\a.flac").</summary>
    public Dictionary<string, DeviceFile> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Salinan yang dibuat (atau dikenali sebagai identik) oleh aplikasi ini, dengan path relatif seperti <see cref="Files"/>.</summary>
    public Dictionary<string, DeviceCopyRecord> Copies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Catatan dari perangkat, atau catatan kosong kalau belum ada, rusak, atau tidak terbaca.</summary>
    public static DeviceManifest Load(string root)
    {
        try
        {
            string path = Path.Combine(root, FileName);
            if (File.Exists(path) && JsonSerializer.Deserialize<DeviceManifest>(File.ReadAllText(path), Json) is { } loaded)
            {
                // Disalin satu per satu: kunci yang hanya berbeda huruf besar-kecilnya (file yang diedit tangan) tidak boleh
                // menggagalkan semuanya
                var manifest = new DeviceManifest();

                // Catatan dari versi lama tidak menyimpan semua yang dibutuhkan sekarang: tag lagunya dibaca ulang, daftar
                // salinannya tetap dipakai
                if (loaded.Version >= CurrentVersion)
                {
                    foreach (var (key, value) in loaded.Files ?? [])
                        if (value is not null) manifest.Files.TryAdd(key, value);
                }
                foreach (var (key, value) in loaded.Copies ?? [])
                    if (value is not null) manifest.Copies.TryAdd(key, value);
                return manifest;
            }
        }
        catch (Exception)
        {
            // Dibuat ulang dari isi perangkat
        }
        return new DeviceManifest();
    }

    /// <summary>
    /// Menyimpan catatan sebagai file tersembunyi, supaya tidak muncul di daftar file pemutarnya. Ditulis ke file sementara dulu,
    /// supaya catatan lama tidak hilang kalau perangkat dicabut di tengah penulisan.
    /// </summary>
    public void Save(string root)
    {
        string path = Path.Combine(root, FileName);
        string temporary = path + $".{Guid.NewGuid():N}.tmp";
        Version = CurrentVersion;
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
            if (File.Exists(path))
                File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.Hidden);
            File.Move(temporary, path, overwrite: true);
            File.SetAttributes(path, FileAttributes.Hidden);
        }
        catch
        {
            DeviceCopy.TryDelete(temporary);
            throw;
        }
    }
}

/// <summary>Satu lagu di perangkat: ukuran dan waktu ubahnya (untuk tahu kapan perlu dibaca ulang), dan tag-nya.</summary>
public sealed record DeviceFile(long Size, long ModifiedUtcTicks, string Title, string Artist, string Album, double Seconds)
{
    /// <summary>Nomor track. Null di catatan lama (sebelum nomor ini dicatat) dan di lagu tanpa nomor.</summary>
    public int? TrackNumber { get; init; }

    internal bool Matches(string path) => new FileInfo(path) is { Exists: true } info &&
        info.Length == Size && info.LastWriteTimeUtc.Ticks == ModifiedUtcTicks;
}

/// <summary>Lagu library asal sebuah salinan, dengan ukuran dan waktu ubahnya saat disalin.</summary>
public sealed record DeviceCopyRecord(string Source, long SourceSize, long SourceModifiedUtcTicks)
{
    /// <summary>Isi lirik terakhir yang dikirim dari PC. Null pada catatan lama atau lirik milik perangkat.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LyricsHash { get; init; }
}

/// <summary>
/// Sync ke pemutar portabel atau kartu SD (misalnya Echo Mini di drive H:). Lagu yang sudah ada di perangkat dikenali dari nama
/// file dan durasinya, atau dari tag-nya, jadi juga lagu yang dulu disalin dengan nama folder lain; lagu itu tidak disalin lagi.
/// Lagu yang belum ada disalin dengan struktur folder library: "D:\music\Japan\Yorushika\a.flac" dari folder library
/// "D:\music\Japan" menjadi "H:\Japan\Yorushika\a.flac". File .lrc bernama sama ikut disalin. Tidak ada file yang dihapus, dan
/// file di perangkat yang bukan salinan dari aplikasi ini tidak pernah ditimpa.
/// </summary>
public static class DeviceCopy
{
    private const int BufferSize = 1 << 20;

    // Penanda file sementara: "01 a.copying.flac". Ekstensi aslinya tetap di belakang supaya TagLib mengenali formatnya.
    internal const string TemporaryMarker = ".copying";

    // Panjang nama sementara tidak bergantung pada judul lagu. Tetap menyimpan ekstensi yang dibutuhkan TagLib.
    internal static string TemporaryPath(string path) =>
        Path.Combine(Path.GetDirectoryName(path)!, $"{Guid.NewGuid():N}{TemporaryMarker}{Path.GetExtension(path)}");

    // Durasi lagu yang sama bisa berbeda sedikit antara dua rip atau dua format
    private const double DurationTolerance = 2;

    // Artis, album, dan nomor track sama: master yang sedikit berbeda (misalnya hening di akhir) masih lagu yang sama
    private const double SameTrackDuration = 5;

    // File dengan nama sama: durasinya harus praktis identik (audionya sama, hanya tag-nya yang mungkin berbeda)
    private const double SameFileDuration = 0.5;

    // exFAT dan FAT32 menyimpan waktu ubah dengan ketelitian 10 ms sampai 2 detik
    private static readonly long TimeTolerance = TimeSpan.FromSeconds(2).Ticks;

    /// <summary>
    /// Tempat salinan sebuah file di <paramref name="destinationRoot"/>: nama folder library-nya, lalu path di dalam folder itu.
    /// File di folder library yang berupa root drive tidak diberi folder tambahan, begitu juga kalau folder tujuan yang dipilih
    /// bernama sama dengan folder library-nya ("H:\Vocaloid" untuk "D:\music\Vocaloid", bukan "H:\Vocaloid\Vocaloid"). File di
    /// luar library masuk ke folder induknya.
    /// </summary>
    public static string DestinationFor(string source, IReadOnlyList<string> libraryFolders, string destinationRoot)
    {
        string root = LibraryPaths.NormalizeFolder(destinationRoot);
        string rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));

        // Folder terdalam yang memuat file ini, kalau folder library saling bertumpuk
        string? folder = libraryFolders
            .Select(LibraryPaths.NormalizeFolder)
            .Where(f => LibraryPaths.IsUnder(source, f))
            .OrderByDescending(f => f.Length)
            .FirstOrDefault();

        if (folder is null)
        {
            string parent = Path.GetFileName(Path.GetDirectoryName(source) ?? "");
            return Path.Combine(root, parent, Path.GetFileName(source));
        }

        string inside = source[folder.Length..];
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return name.Length == 0 || string.Equals(name, rootName, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(root, inside)
            : Path.Combine(root, name, inside);
    }

    /// <summary>
    /// True kalau <paramref name="root"/> berada di dalam salah satu folder library (atau sama dengannya): salinan bisa menimpa
    /// lagu library sendiri, jadi folder seperti itu tidak boleh dipakai sebagai perangkat.
    /// </summary>
    public static bool IsInsideLibrary(string root, IReadOnlyList<string> libraryFolders)
    {
        string normalized = LibraryPaths.NormalizeFolder(root);
        return libraryFolders.Any(f => LibraryPaths.IsUnder(normalized, LibraryPaths.NormalizeFolder(f)));
    }

    /// <summary>
    /// Membaca isi perangkat ke <paramref name="manifest"/>: lagu baru atau yang berubah dibaca tag-nya, yang lain memakai
    /// catatan sebelumnya, dan lagu yang sudah tidak ada dibuang dari catatan. File yang berubah di luar aplikasi ini tidak lagi
    /// dianggap salinannya. Sisa file sementara dari penyalinan yang terputus dihapus. Butuh beberapa detik untuk ribuan lagu
    /// pertama kali, jadi jalankan di luar UI thread.
    /// </summary>
    public static void RefreshIndex(string root, DeviceManifest manifest, IProgress<int>? progress = null,
        CancellationToken cancellation = default)
    {
        root = LibraryPaths.NormalizeFolder(root);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.Hidden,
        };

        int count = 0;
        foreach (string path in Directory.EnumerateFiles(root, "*", options))
        {
            cancellation.ThrowIfCancellationRequested();

            // Salinan setengah jadi (perangkat dicabut, atau aplikasi ditutup paksa): tag dan durasinya bisa terbaca lengkap
            // walaupun audionya terpotong, jadi tidak boleh dianggap lagu
            if (IsTemporary(path))
            {
                TryDelete(path);
                continue;
            }
            if (!AudioFiles.IsAudioFile(path))
                continue;

            string relative = path[root.Length..];
            seen.Add(relative);
            var info = new FileInfo(path);
            if (manifest.Files.TryGetValue(relative, out var known))
            {
                if (known.Size == info.Length && known.ModifiedUtcTicks == info.LastWriteTimeUtc.Ticks)
                    continue;

                // Diganti atau diubah di luar aplikasi ini: bukan salinan kita lagi. Hanya ukurannya yang dibandingkan: FAT32
                // menyimpan waktu lokal, jadi pergantian zona waktu menggeser waktu ubah semua file tanpa ada yang berubah.
                if (known.Size != info.Length)
                    manifest.Copies.Remove(relative);
            }

            var track = TagReader.Read(path, FileStamp.From(info), out _);
            manifest.Files[relative] = Describe(track, info);
            progress?.Report(++count);
        }

        foreach (string gone in manifest.Files.Keys.Where(k => !seen.Contains(k)).ToList())
            manifest.Files.Remove(gone);
        foreach (string gone in manifest.Copies.Keys.Where(k => !seen.Contains(k)).ToList())
            manifest.Copies.Remove(gone);
    }

    // Hanya file sementara buatan CopyAsync: lagu dan .lrc. "Laporan.copying.docx" milik pengguna tidak disentuh.
    private static bool IsTemporary(string path) =>
        Path.GetFileNameWithoutExtension(path).EndsWith(TemporaryMarker, StringComparison.OrdinalIgnoreCase)
        && (AudioFiles.IsAudioFile(path) || Path.GetExtension(path).Equals(".lrc", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Membandingkan lagu-lagu ini dengan isi perangkat (catatan dari <see cref="RefreshIndex"/>), berurutan dan tanpa
    /// duplikat. Lagu yang file-nya hilang dari PC dilewati. Lagu di perangkat yang identik dengan lagu library-nya (ukuran dan
    /// waktu ubah sama, di tempat salinannya) langsung dicatat sebagai salinan di <paramref name="manifest"/>, supaya perubahan di PC
    /// nanti ikut terkirim.
    /// </summary>
    /// <param name="movedOnPc">
    /// Riwayat pindah file library (path lama → path sekarang, LibraryDatabase.GetPathMoves). Salinan yang tercatat dari path
    /// lama yang sudah tidak ada dianggap salinan lagu di path sekarang, dan masuk <see cref="DeviceCopyPlan.MovedCopies"/>.
    /// </param>
    public static DeviceCopyPlan Plan(IReadOnlyList<Track> tracks, IReadOnlyList<string> libraryFolders, string root,
        DeviceManifest manifest, IReadOnlyDictionary<string, string>? movedOnPc = null)
    {
        root = LibraryPaths.NormalizeFolder(root);
        var device = new DeviceLookup(manifest, libraryFolders, root, libraryOnly: false);
        var libraryOnDevice = new DeviceLookup(manifest, libraryFolders, root, libraryOnly: true);

        // Salinan yang tercatat langsung dari path lagu, dan salinan yang tercatat dari path lama lagu yang dipindah di PC
        // (Salinan dari path lama milik lagu yang sudah pindah bukan salinan file yang sekarang ada di path itu.)
        var recorded = manifest.Copies.Select(c => (Copy: c, Now: CurrentSource(c.Value, manifest.Files.GetValueOrDefault(c.Key), movedOnPc))).ToList();
        bool Moved((KeyValuePair<string, DeviceCopyRecord> Copy, string Now) c) =>
            !string.Equals(c.Now, c.Copy.Value.Source, StringComparison.OrdinalIgnoreCase);
        var sources = recorded.Where(c => !Moved(c))
            .GroupBy(c => c.Copy.Value.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Copy, StringComparer.OrdinalIgnoreCase);
        var movedSources = recorded.Where(Moved)
            .GroupBy(c => c.Now, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Copy).ToList(), StringComparer.OrdinalIgnoreCase);
        var movedCopies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedLibrary = libraryFolders.Select(LibraryPaths.NormalizeFolder).ToList();

        // Folder library bisa berada di perangkat itu sendiri (misalnya H:\Music): file di sana milik library, tidak pernah ditulis
        bool InLibrary(string path) => normalizedLibrary.Any(f => LibraryPaths.IsUnder(path, f));

        var toCopy = new List<DeviceCopyItem>();
        var playlist = new List<DevicePlaylistEntry>();
        var conflicts = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Satu file di perangkat hanya untuk satu lagu library: album "another vocal" berisi lagu dengan judul, album, dan
        // durasi yang sama, hanya penyanyinya yang berbeda
        var claimed = new HashSet<string>(manifest.Copies.Keys, StringComparer.OrdinalIgnoreCase);
        int onDevice = 0, copies = 0, changed = 0, missing = 0;

        foreach (var track in tracks)
        {
            if (!seen.Add(track.FilePath))
                continue;
            if (!File.Exists(track.FilePath))
            {
                missing++;
                continue;
            }

            var source = new FileInfo(track.FilePath);
            string destination = DestinationFor(track.FilePath, libraryFolders, root);
            string relative = destination[root.Length..];

            // Folder library yang memang berada di perangkat: lagunya sudah di sana
            if (LibraryPaths.IsUnder(track.FilePath, root))
            {
                playlist.Add(new DevicePlaylistEntry(track, track.FilePath));
                onDevice++;
                continue;
            }

            // Salinan dari aplikasi ini: sama selama lagu aslinya tidak berubah sejak disalin
            // Lagu yang dipindah di PC: salinannya tetap dianggap lagu ini di tempat lamanya, kalau isinya sama (stempel sama)
            // atau tag-nya cocok. DeviceSync memindahkannya ke tempat barunya (atau menyalin ulang kalau lagunya juga
            // berubah); di sini tidak ada yang disalin. Salinan langsung yang masih sama didahulukan.
            bool hasDirect = sources.TryGetValue(track.FilePath, out var direct) && manifest.Files.ContainsKey(direct.Key);
            if (!(hasDirect && SameStamp(direct.Value, source))
                && movedSources.TryGetValue(track.FilePath, out var candidates)
                && candidates.FirstOrDefault(c => manifest.Files.TryGetValue(c.Key, out var file) && !InLibrary(root + c.Key)
                                                  && (SameStamp(c.Value, source) || IsSameSong(track, file, SameTrackDuration)))
                    is { Key: not null } movedCopy)
            {
                movedCopies.Add(movedCopy.Key);
                playlist.Add(new DevicePlaylistEntry(track, root + movedCopy.Key));
                onDevice++;
                continue;
            }

            if (hasDirect)
            {
                var copied = direct;
                string copyPath = root + copied.Key;
                if (SameStamp(copied.Value, source))
                {
                    playlist.Add(new DevicePlaylistEntry(track, copyPath));
                    AddLyricsIfMissing(track, copyPath, overwrite: true);
                    onDevice++;
                }
                else if (!InLibrary(copyPath) && destinations.Add(copyPath))
                {
                    // Lagu aslinya berubah: salinannya diganti di tempat yang sama
                    AddCopy(track, source, copyPath, overwrite: true);
                    changed++;
                }
                else
                {
                    conflicts.Add(copyPath);
                }
                continue;
            }

            // Lagu yang sudah ada di perangkat dengan nama atau folder lain (misalnya disalin lewat File Explorer)
            if (FindOnDevice(track, device, relative, claimed) is { } match)
            {
                claimed.Add(match);
                string matchPath = root + match;
                var file = manifest.Files[match];
                if (!InLibrary(matchPath) && string.Equals(match, relative, StringComparison.OrdinalIgnoreCase) && file.Size == source.Length
                    && Math.Abs(file.ModifiedUtcTicks - source.LastWriteTimeUtc.Ticks) <= TimeTolerance)
                    manifest.Copies[match] = new DeviceCopyRecord(track.FilePath, source.Length, source.LastWriteTimeUtc.Ticks);

                playlist.Add(new DevicePlaylistEntry(track, matchPath));
                AddLyricsIfMissing(track, matchPath, overwrite: manifest.Copies.ContainsKey(match));
                onDevice++;
                continue;
            }

            // Lagu yang sama ada di folder library yang berada di perangkat itu sendiri: sudah ada di sana, jadi tidak disalin
            // dobel. File itu milik library, jadi tidak pernah dicatat sebagai salinan, ditimpa, atau diberi lirik.
            if (FindOnDevice(track, libraryOnDevice, relative, claimed) is { } libraryMatch
                && IsSameSong(track, manifest.Files[libraryMatch]))
            {
                claimed.Add(libraryMatch);
                playlist.Add(new DevicePlaylistEntry(track, root + libraryMatch));
                onDevice++;
                continue;
            }

            // Lagu baru. Tempatnya tidak boleh berisi file lain (bukan salinan kita), tidak boleh dipakai dua lagu playlist ini
            // (dua folder library dengan nama sama), dan tidak boleh berada di dalam library.
            if (File.Exists(destination) || InLibrary(destination) || !destinations.Add(destination))
            {
                conflicts.Add(destination);
                continue;
            }
            AddCopy(track, source, destination, overwrite: false);
            copies++;
        }

        return new DeviceCopyPlan(root, toCopy, playlist, onDevice, copies, changed, missing, conflicts) { MovedCopies = movedCopies };

        void AddCopy(Track track, FileInfo source, string destination, bool overwrite)
        {
            toCopy.Add(new DeviceCopyItem(track.FilePath, destination, source.Length, IsSong: true, overwrite));
            playlist.Add(new DevicePlaylistEntry(track, destination));

            string lyrics = Path.ChangeExtension(track.FilePath, ".lrc");
            string lyricsCopy = Path.ChangeExtension(destination, ".lrc");
            if (File.Exists(lyrics) && (overwrite || !File.Exists(lyricsCopy)) && !InLibrary(lyricsCopy) && destinations.Add(lyricsCopy))
                toCopy.Add(new DeviceCopyItem(lyrics, lyricsCopy, new FileInfo(lyrics).Length, IsSong: false, overwrite));
        }

        // Lagu yang sudah ada: file .lrc baru di PC ikut dikirim. Yang sudah ada di perangkat hanya diganti kalau lagunya salinan
        // kita dan isinya berbeda.
        void AddLyricsIfMissing(Track track, string devicePath, bool overwrite)
        {
            string lyrics = Path.ChangeExtension(track.FilePath, ".lrc");
            if (!File.Exists(lyrics))
                return;
            string lyricsCopy = Path.ChangeExtension(devicePath, ".lrc");
            if (InLibrary(lyricsCopy))
                return;
            var from = new FileInfo(lyrics);
            var there = new FileInfo(lyricsCopy);
            if (there.Exists && (!overwrite || (there.Length == from.Length && SameTime(there.LastWriteTimeUtc, from.LastWriteTimeUtc))))
                return;
            if (destinations.Add(lyricsCopy))
                toCopy.Add(new DeviceCopyItem(lyrics, lyricsCopy, from.Length, IsSong: false, Overwrite: there.Exists) { SongPath = devicePath });
        }
    }

    /// <summary>
    /// Path lagu sekarang untuk sumber sebuah salinan: path lama yang tercatat di riwayat pindah diganti path barunya,
    /// kecuali file yang sekarang ada di path lama itu memang file asal salinan ini: stempelnya sama (file lain yang kemudian
    /// dipindah ke path itu dan disalin dari sana), atau tag-nya lagu yang sama dengan salinannya (<paramref name="copy"/>;
    /// misalnya rip baru lagu itu yang ditaruh lagi di sana).
    /// </summary>
    internal static string CurrentSource(DeviceCopyRecord record, DeviceFile? copy, IReadOnlyDictionary<string, string>? movedOnPc)
    {
        if (movedOnPc is null || !movedOnPc.TryGetValue(record.Source, out string? current))
            return record.Source;
        var there = new FileInfo(record.Source);
        if (!there.Exists)
            return current;
        if (SameStamp(record, there))
            return record.Source;
        return copy is not null && IsSameSong(TagReader.Read(record.Source, FileStamp.From(there), out _), copy, SameTrackDuration)
            ? record.Source
            : current;
    }

    internal static bool SameStamp(DeviceCopyRecord record, FileInfo source) =>
        record.SourceSize == source.Length && Math.Abs(record.SourceModifiedUtcTicks - source.LastWriteTimeUtc.Ticks) <= TimeTolerance;

    private static bool SameTime(DateTime a, DateTime b) => Math.Abs((a - b).Ticks) <= TimeTolerance;

    /// <summary>
    /// Lagu yang sama di perangkat, dikenali dengan salah satu dari dua cara:
    /// 1. Nama file sama dan durasinya praktis sama (<see cref="SameFileDuration"/>), dan tempatnya, nama folder induknya, atau
    ///    salah satu tag-nya sama: lagu yang tag-nya diedit di PC setelah disalin, dan file tanpa tag seperti WAV.
    /// 2. Judul sama, lalu salah satu dari: artis dan album sama dengan durasi hampir sama (<see cref="DurationTolerance"/>);
    ///    artis sama dengan durasi praktis identik (<see cref="SameFileDuration"/>, misalnya lagu single yang juga ada di
    ///    album); atau album dan nomor track sama dengan durasi praktis identik (tag artis yang diedit). Versi cover, judul
    ///    umum seperti "Intro" di album lain, dan versi penyanyi lain di album "another vocal" tetap dianggap lagu lain.
    /// File yang sudah dipasangkan dengan lagu lain (<paramref name="claimed"/>) dilewati. Kalau ada beberapa, yang di tempat
    /// salinannya didahulukan.
    /// </summary>
    private static string? FindOnDevice(Track track, DeviceLookup device, string preferred, IReadOnlySet<string> claimed)
    {
        double seconds = track.Duration.TotalSeconds;
        var matches = new List<string>();

        string title = NormalizeTitle(track.Title ?? Path.GetFileNameWithoutExtension(track.FilePath));
        string artist = Normalize(track.Artist), album = Normalize(track.Album);

        // Nama file umum ("01.flac", "Track 1.wav") ada di banyak album: selain nama dan durasinya, tempatnya, folder
        // induknya, atau salah satu tag-nya juga harus sama
        string parent = Path.GetFileName(Path.GetDirectoryName(track.FilePath) ?? "");
        if (device.ByFileName.TryGetValue(Path.GetFileName(track.FilePath), out var sameName))
        {
            matches.AddRange(sameName
                .Where(c => Math.Abs(c.Value.Seconds - seconds) <= SameFileDuration
                            && (string.Equals(c.Key, preferred, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(Path.GetFileName(Path.GetDirectoryName(c.Key)), parent, StringComparison.OrdinalIgnoreCase)
                                || (title.Length > 0 && NormalizeTitle(c.Value.Title) == title)
                                || (artist.Length > 0 && Normalize(c.Value.Artist) == artist)
                                || (album.Length > 0 && Normalize(c.Value.Album) == album)))
                .Select(c => c.Key));
        }

        if (matches.Count == 0 && title.Length > 0 && device.ByTitle.TryGetValue(title, out var sameTitle))
        {
            matches.AddRange(sameTitle
                .Where(c =>
                {
                    double difference = Math.Abs(c.Value.Seconds - seconds);
                    bool sameArtist = artist.Length > 0 && Normalize(c.Value.Artist) == artist;
                    bool sameAlbum = album.Length > 0 && Normalize(c.Value.Album) == album;
                    bool sameTrack = track.TrackNumber is { } number && c.Value.TrackNumber == number;
                    return (sameArtist && sameAlbum && difference <= DurationTolerance)
                           || (sameArtist && sameAlbum && sameTrack && difference <= SameTrackDuration)
                           || (sameArtist && difference <= SameFileDuration)
                           || (sameAlbum && sameTrack && difference <= SameFileDuration);
                })
                .Select(c => c.Key));
        }

        matches.RemoveAll(claimed.Contains);
        return matches.FirstOrDefault(m => string.Equals(m, preferred, StringComparison.OrdinalIgnoreCase))
               ?? matches.FirstOrDefault();
    }

    /// <summary>
    /// Pemeriksaan ketat bahwa file di perangkat adalah lagu ini: judul sama, durasi hampir sama, dan artis atau album sama (yang
    /// tidak kosong di kedua sisi). Dipakai sebelum menganggap lagu sudah ada tanpa disalin, dan sebelum menghapus versi lama.
    /// </summary>
    internal static bool IsSameSong(Track track, DeviceFile file, double durationTolerance = DurationTolerance)
    {
        string title = NormalizeTitle(track.Title ?? Path.GetFileNameWithoutExtension(track.FilePath));
        string artist = Normalize(track.Artist), album = Normalize(track.Album);
        string otherArtist = Normalize(file.Artist), otherAlbum = Normalize(file.Album);
        return title.Length > 0 && NormalizeTitle(file.Title) == title
               && Math.Abs(file.Seconds - track.Duration.TotalSeconds) <= durationTolerance
               && ((artist.Length > 0 && artist == otherArtist) || (album.Length > 0 && album == otherAlbum));
    }

    /// <summary>Isi perangkat yang dikelompokkan untuk <see cref="FindOnDevice"/>: menurut nama file, dan menurut judul.</summary>
    /// <remarks>
    /// File di folder library yang berada di perangkat itu sendiri (folder library di kartu SD) tidak ikut: file itu lagu
    /// library tersendiri, bukan salinan yang boleh diganti atau dihapus.
    /// </remarks>
    private sealed class DeviceLookup(DeviceManifest manifest, IReadOnlyList<string> libraryFolders, string root, bool libraryOnly)
    {
        // libraryOnly: justru hanya file di folder library di perangkat (lihat Plan)
        private readonly List<KeyValuePair<string, DeviceFile>> _files = manifest.Files
            .Where(f => libraryFolders.Any(l => LibraryPaths.IsUnder(root + f.Key, LibraryPaths.NormalizeFolder(l))) == libraryOnly)
            .ToList();

        public Dictionary<string, List<KeyValuePair<string, DeviceFile>>> ByFileName => field ??= _files
            .GroupBy(f => Path.GetFileName(f.Key), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, List<KeyValuePair<string, DeviceFile>>> ByTitle => field ??= _files
            .GroupBy(f => NormalizeTitle(f.Value.Title), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Teks untuk membandingkan tag: huruf lebar dan sempit disamakan (NFKC, misalnya "！" dan "!"), huruf kecil, tanpa spasi
    /// dan tanda baca.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex FeaturingPart = new(
        @"[\(\[（]\s*(feat\.?|ft\.?|featuring|with)\s[^\)\]）]*[\)\]）]",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Judul untuk dibandingkan: seperti <see cref="Normalize"/>, tanpa "(feat. …)", yang kadang ditulis di judul dan kadang di artis.</summary>
    internal static string NormalizeTitle(string? title) => Normalize(title is null ? null : FeaturingPart.Replace(title, ""));

    internal static string Normalize(string? text) => text is null ? "" : new string(text.Normalize(NormalizationForm.FormKC)
        .ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c)).ToArray());

    internal static DeviceFile Describe(Track track, FileInfo info) => new(
        info.Length, info.LastWriteTimeUtc.Ticks,
        track.Title ?? Path.GetFileNameWithoutExtension(info.Name), track.Artist ?? "", track.Album ?? "", track.Duration.TotalSeconds)
    {
        TrackNumber = track.TrackNumber,
    };

    /// <summary>
    /// Menyalin file di <see cref="DeviceCopyPlan.ToCopy"/> lalu mencatatnya di <paramref name="manifest"/> (simpan sendiri
    /// sesudahnya, juga kalau dibatalkan atau gagal). Setiap file ditulis ke file sementara dulu, lalu diganti namanya, supaya
    /// perangkat yang dicabut atau penyalinan yang dibatalkan tidak meninggalkan lagu setengah jadi dengan nama aslinya. File
    /// yang muncul di tempat tujuan sementara itu (dan bukan salinan kita) tidak ditimpa: penyalinan berhenti dengan IOException.
    /// </summary>
    /// <param name="shrinkCover">
    /// Kalau diisi, cover di salinan lagu yang terlalu besar untuk pemutar portabel (lihat <see cref="DeviceCover.NeedsShrink"/>)
    /// diganti dengan hasilnya. File asli di library tidak diubah. Null dari fungsi ini: cover dibiarkan.
    /// </param>
    /// <param name="accept">
    /// Kalau diisi, dipanggil untuk setiap lagu dengan path salinan sementaranya, sebelum salinan itu menggantikan apa pun. False:
    /// salinan dibuang dan lagu itu dilewati (file lama di tempat tujuan tetap utuh); lagu berikutnya tetap disalin.
    /// </param>
    public static async Task CopyAsync(DeviceCopyPlan plan, DeviceManifest manifest, Func<byte[], Task<byte[]?>>? shrinkCover,
        IProgress<DeviceCopyProgress>? progress, CancellationToken cancellation, Func<DeviceCopyItem, string, bool>? accept = null,
        Action<DeviceCopyItem, DeviceCoverStatus>? installed = null)
    {
        var files = plan.ToCopy;
        long total = plan.BytesToCopy, done = 0;
        var buffer = new byte[BufferSize];
        var tracks = plan.Playlist
            .GroupBy(p => p.Track.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Track, StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < files.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var file = files[i];
            long before = done;
            int number = i + 1;
            // Plan selalu menaruh lirik persis setelah lagu. Siapkan keduanya sebelum menerbitkan audio
            // atau mencatatnya sebagai selesai, juga saat pembatalan tiba di tengah penulisan lirik.
            var sidecar = file.IsSong && number < files.Count && !files[number].IsSong
                && string.Equals(Path.ChangeExtension(file.Destination, ".lrc"), files[number].Destination, StringComparison.OrdinalIgnoreCase)
                ? files[++i] : null;
            if (file.Lyrics is null && (sidecar is not null || !file.IsSong))
            {
                // Rencana langsung dari Plan juga harus melindungi lirik yang diedit di perangkat.
                var lyric = sidecar ?? file;
                var audio = file.IsSong ? file.Destination : file.SongPath;
                var owner = audio is null ? null : manifest.Copies.GetValueOrDefault(audio[plan.Root.Length..]);
                var pair = DeviceLyrics.Inspect(lyric.Source, null, lyric.Destination);
                if (pair.Conflicts(lyric.Overwrite ? owner?.LyricsHash : null))
                    throw new IOException($"Different lyrics already exist at {lyric.Destination}.");
                file = file with { Lyrics = pair };
            }
            progress?.Report(new DeviceCopyProgress(number, files.Count, done, total, Path.GetFileName(file.Source)));
            Directory.CreateDirectory(Path.GetDirectoryName(file.Destination)!);
            string temporary = TemporaryPath(file.Destination);
            string? lyricTemp = null;
            var cover = DeviceCoverStatus.None;
            try
            {
                var source = new FileInfo(file.Source);
                source.Refresh();
                await CopyFileAsync(file.Source, temporary, number);

                // Cover yang gagal diganti di tengah penulisan bisa merusak salinannya: salin ulang apa adanya
                if (file.IsSong && shrinkCover is not null)
                {
                    var result = await DeviceCover.ShrinkInFileAsync(temporary, shrinkCover).ConfigureAwait(false);
                    cover = result.Status;
                    if (result.RestoreOriginal)
                    {
                        done = before;
                        await CopyFileAsync(file.Source, temporary, number);
                    }
                }

                if (file.IsSong && accept is not null && !accept(file, temporary))
                {
                    TryDelete(temporary);
                    continue;
                }

                if (sidecar is not null)
                {
                    progress?.Report(new DeviceCopyProgress(number + 1, files.Count, done, total, Path.GetFileName(sidecar.Source)));
                    cancellation.ThrowIfCancellationRequested();
                    lyricTemp = TemporaryPath(sidecar.Destination);
                    await CopyFileAsync(sidecar.Source, lyricTemp, number + 1);
                    File.SetLastWriteTimeUtc(lyricTemp, File.GetLastWriteTimeUtc(sidecar.Source));
                }
                cancellation.ThrowIfCancellationRequested();
                var now = new FileInfo(file.Source);
                if (now.Length != source.Length || now.LastWriteTimeUtc != source.LastWriteTimeUtc
                    || (file.IsSong && file.Overwrite && (!manifest.Files.TryGetValue(file.Destination[plan.Root.Length..], out var previous)
                        || !previous.Matches(file.Destination))))
                    throw new IOException($"Files changed while copying {source.Name}. Refresh the device and try again.");
                File.SetLastWriteTimeUtc(temporary, source.LastWriteTimeUtc);
                void InstallAudio() => File.Move(temporary, file.Destination, overwrite: file.Overwrite);
                if (file.Lyrics is not { } pairToInstall)
                    InstallAudio();
                else if (file.IsSong)
                    pairToInstall.InstallPair(lyricTemp, InstallAudio);
                else
                {
                    pairToInstall.InstallPair(temporary, static () => { });
                    TryDelete(temporary);
                }

                if (file.IsSong)
                {
                    string relative = file.Destination[plan.Root.Length..];
                    var lastSent = manifest.Copies.GetValueOrDefault(relative)?.LyricsHash;
                    manifest.Files[relative] = Describe(tracks[file.Source], new FileInfo(file.Destination));
                    manifest.Copies[relative] = new DeviceCopyRecord(file.Source, source.Length, source.LastWriteTimeUtc.Ticks)
                    {
                        LyricsHash = file.Lyrics?.SentHash(lastSent),
                    };
                }
                else if (file.SongPath is { } audio && manifest.Copies.TryGetValue(audio[plan.Root.Length..], out var record))
                    manifest.Copies[audio[plan.Root.Length..]] = record with { LyricsHash = file.Lyrics?.SentHash(record.LyricsHash) };
                installed?.Invoke(file, cover);
            }
            catch
            {
                TryDelete(temporary);
                throw;
            }
            finally
            {
                if (lyricTemp is not null)
                    TryDelete(lyricTemp);
            }
        }

        async Task CopyFileAsync(string from, string to, int number)
        {
            await using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                BufferSize, useAsync: true);
            await using var output = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
            int read;
            while ((read = await input.ReadAsync(buffer, cancellation)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellation);
                done += read;
                progress?.Report(new DeviceCopyProgress(number, files.Count, done, total, Path.GetFileName(from)));
            }
        }
    }

    internal static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // Perangkat sudah dicabut: tidak ada yang bisa dibereskan
        }
    }
}

/// <summary>Hasil pemeriksaan sampul salinan. None berarti tanpa gambar atau pemeriksaan tidak diminta.</summary>
public enum DeviceCoverStatus { None, Compatible, Resized, NeedsReview }

public sealed class DeviceCoverReport
{
    private readonly List<string> _toReview = [];
    public int Compatible { get; private set; }
    public int Resized { get; private set; }
    public IReadOnlyList<string> ToReview => _toReview;

    internal void Count(DeviceCoverStatus status, string path)
    {
        switch (status)
        {
            case DeviceCoverStatus.Compatible: Compatible++; break;
            case DeviceCoverStatus.Resized: Resized++; break;
            case DeviceCoverStatus.NeedsReview: _toReview.Add(path); break;
        }
    }
}

/// <summary>
/// Cover untuk pemutar portabel. Echo Mini menampilkan semua cover yang berupa JPEG baseline dengan sisi terpanjang paling
/// besar 500 px (diukur dari isi Echo Mini yang cover-nya tampil semua). Cover asli di library sering jauh lebih besar,
/// progressive, atau PNG, dan cover seperti itu bisa tidak tampil.
/// </summary>
public static class DeviceCover
{
    public const int MaxSide = 500;
    public const int MaxBytes = 300 * 1024;

    /// <summary>True kalau cover ini perlu diubah menjadi JPEG baseline dengan sisi terpanjang paling besar <see cref="MaxSide"/>.</summary>
    public static bool NeedsShrink(byte[] image) =>
        FrameMarker(image) != 0xC0 || ImageInfo.Dimensions(image) is not { } size
        || size.Width <= 0 || size.Height <= 0 || Math.Max(size.Width, size.Height) > MaxSide || image.Length > MaxBytes;

    /// <summary>Ukuran baru dengan perbandingan sisi yang sama: sisi terpanjang menjadi <see cref="MaxSide"/> (tidak diperbesar).</summary>
    public static (int Width, int Height) FitSize(int width, int height)
    {
        int longest = Math.Max(width, height);
        if (longest <= MaxSide)
            return (width, height);
        double scale = (double)MaxSide / longest;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>JPEG progressive: frame SOF2, SOF6, SOF10, atau SOF14 muncul sebelum data gambarnya.</summary>
    public static bool IsProgressiveJpeg(byte[] d) => FrameMarker(d) is 0xC2 or 0xC6 or 0xCA or 0xCE;

    private static byte FrameMarker(byte[] d)
    {
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8)
            return 0;

        for (int i = 2; i + 3 < d.Length;)
        {
            if (d[i] != 0xFF)
                return 0;
            byte marker = d[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker is 0xDA or 0xD9)
                return 0;
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return marker;
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }
            int length = (d[i + 2] << 8) | d[i + 3];
            if (length < 2) return 0;
            i += 2 + length;
        }
        return 0;
    }

    internal static byte[]? ReadFront(string path)
    {
        using var file = TagLib.File.Create(path);
        var pictures = file.Tag.Pictures;
        var front = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pictures.FirstOrDefault();
        return front?.Data.Data;
    }

    /// <summary>
    /// Mengganti cover di salinan sementara dengan satu front cover dari <paramref name="shrink"/>, kalau cover-nya perlu
    /// dikecilkan. MP3 ditulis sebagai ID3v2.3, yang dibaca semua pemutar portabel. Cover yang tidak bisa dibaca atau diubah
    /// dibiarkan dan dilaporkan. Jika penulisan gagal atau hasilnya tidak cocok, pulihkan salinan dari sumber.
    /// </summary>
    internal static async Task<(DeviceCoverStatus Status, bool RestoreOriginal)> ShrinkInFileAsync(
        string path, Func<byte[], Task<byte[]?>> shrink)
    {
        byte[]? small;
        try
        {
            if (ReadFront(path) is not { } cover)
                return (DeviceCoverStatus.None, false);

            if (!NeedsShrink(cover))
                return (DeviceCoverStatus.Compatible, false);
            small = await shrink(cover).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (DeviceCoverStatus.NeedsReview, false);
        }
        if (small is null || NeedsShrink(small))
            return (DeviceCoverStatus.NeedsReview, false);

        try
        {
            lock (TagEditor.Id3VersionGate)
            {
                byte previousVersion = TagLib.Id3v2.Tag.DefaultVersion;
                bool previousForce = TagLib.Id3v2.Tag.ForceDefaultVersion;
                try
                {
                    TagLib.Id3v2.Tag.DefaultVersion = 3;
                    TagLib.Id3v2.Tag.ForceDefaultVersion = true;
                    using var file = TagLib.File.Create(path);
                    file.Tag.Pictures =
                    [
                        new TagLib.Picture(new TagLib.ByteVector(small)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/jpeg" },
                    ];
                    file.Save();
                }
                finally
                {
                    TagLib.Id3v2.Tag.DefaultVersion = previousVersion;
                    TagLib.Id3v2.Tag.ForceDefaultVersion = previousForce;
                }
            }

            // Ruang cover lama yang ditinggalkan TagLib sebagai padding ikut dibuang
            if (Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase))
                FlacArtwork.RemovePadding(path);
            using var check = TagLib.File.Create(path);
            var saved = check.Tag.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover);
            return saved is not null && saved.Data.Data.AsSpan().SequenceEqual(small)
                ? (DeviceCoverStatus.Resized, false) : (DeviceCoverStatus.NeedsReview, true);
        }
        catch (Exception)
        {
            return (DeviceCoverStatus.NeedsReview, true);
        }
    }
}
