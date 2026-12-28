using System.IO.Enumeration;

namespace MusicPlayer.Library;

/// <summary>
/// File audio yang dikenali aplikasi, dipakai bersama oleh scanner library dan lagu yang dibuka dari luar (Open with di
/// Explorer, atau file dan folder yang di-drop ke jendela).
/// </summary>
public static class AudioFiles
{
    private static readonly HashSet<string> SupportedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".wav", ".aac", ".m4a" };

    /// <summary>Ekstensi yang didukung; sama dengan yang didaftarkan untuk "Open with" di Package.appxmanifest.</summary>
    public static readonly IReadOnlySet<string> Extensions = SupportedExtensions;

    public static bool IsAudioFile(string path) => IsAudioName(Path.GetFileName(path.AsSpan()));

    private static bool IsAudioName(ReadOnlySpan<char> name) =>
        !name.StartsWith("._", StringComparison.Ordinal) // abaikan berkas pendamping macOS
        && SupportedExtensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Path.GetExtension(name));

    /// <summary>
    /// Apakah perubahan di folder library ini bisa mengubah isi library, untuk scan otomatis (LibraryWatcher): file audio
    /// yang ditambah, diubah, dihapus, atau diganti namanya, dan folder yang dibuat atau diganti namanya (folder bisa
    /// bernama "vol.3", jadi dicek di disk, bukan dari ekstensinya). Yang dihapus selalu dihitung, karena tidak bisa
    /// dicek lagi apakah itu folder. Perubahan file lain, misalnya cover atau .lrc, tidak.
    /// </summary>
    /// <param name="oldPath">Path sebelumnya, untuk <see cref="WatcherChangeTypes.Renamed"/>.</param>
    public static bool MayAffectLibrary(WatcherChangeTypes change, string path, string? oldPath = null) => change switch
    {
        WatcherChangeTypes.Deleted => true,
        WatcherChangeTypes.Changed => IsAudioFile(path),
        WatcherChangeTypes.Renamed => IsAudioFile(path) || (oldPath is not null && IsAudioFile(oldPath)) || Directory.Exists(path),
        _ => IsAudioFile(path) || Directory.Exists(path),
    };

    private static readonly EnumerationOptions FolderOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    /// <summary>File audio di dalam folder, termasuk semua subfolder-nya. File tersembunyi dan file sistem dilewati.</summary>
    public static IEnumerable<string> InFolder(string folder) =>
        Directory.EnumerateFiles(folder, "*", FolderOptions).Where(IsAudioFile);

    // Saring nama dari buffer enumerasi sebelum membuat path. Di Windows ukuran dan
    // waktu ubah sudah tersedia di entri folder, tanpa perlu membuat FileInfo.
    internal static IEnumerable<(string Path, FileStamp Stamp)?> ForScan(string folder) =>
        new FileSystemEnumerable<(string, FileStamp)?>(folder, ReadEntry, FolderOptions)
        {
            ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory && IsAudioName(entry.FileName),
        };

    private static (string, FileStamp)? ReadEntry(ref FileSystemEntry entry)
    {
        try
        {
            return (entry.ToFullPath(), new FileStamp(entry.Length, entry.LastWriteTimeUtc.UtcTicks));
        }
        catch (IOException)
        {
            return null; // File terhapus atau dipindah saat scan berjalan.
        }
    }

    /// <summary>
    /// File audio dari file dan folder yang dibuka atau di-drop sekaligus, diurutkan menurut path supaya lagu satu album
    /// berurutan sesuai nomor track di nama file-nya. Folder ikut diambil isinya, termasuk subfolder; file lain dan path
    /// yang sudah tidak ada dilewati, dan file yang sama hanya sekali.
    /// </summary>
    public static List<string> Expand(IEnumerable<string> paths)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (Directory.Exists(path))
                files.UnionWith(InFolder(path));
            else if (File.Exists(path) && IsAudioFile(path))
                files.Add(Path.GetFullPath(path));
        }
        return files.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Lagu untuk file-file ini, dengan urutan yang sama. Lagu yang ada di library memakai datanya dari sana, supaya
    /// favorit, riwayat putar, dan playlist-nya tetap tersambung. Yang tidak ada dibaca langsung dari tag-nya, tanpa
    /// ditambahkan ke library. Membaca tag bisa lama untuk banyak file, jadi panggil di luar UI thread.
    /// </summary>
    public static List<Track> ToTracks(LibraryDatabase database, IReadOnlyList<string> files)
    {
        var inLibrary = database.GetTracksByPath(files);
        var tracks = new List<Track>(files.Count);
        foreach (string file in files)
        {
            if (inLibrary.TryGetValue(file, out var track))
            {
                tracks.Add(track);
                continue;
            }

            try
            {
                tracks.Add(TagReader.Read(file, FileStamp.From(new FileInfo(file)), out _));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // File-nya baru saja dipindah atau dihapus, atau tidak boleh dibaca
            }
        }
        return tracks;
    }
}
