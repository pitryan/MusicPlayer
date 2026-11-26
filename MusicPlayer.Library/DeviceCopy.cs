namespace MusicPlayer.Library;

/// <summary>Satu file yang dikirim ke perangkat: lagu, atau file .lrc di sebelahnya.</summary>
public sealed record DeviceCopyItem(string Source, string Destination, long Size, bool NeedsCopy);

/// <summary>Apa saja yang akan disalin ke perangkat, dan berapa yang sudah ada di sana.</summary>
public sealed record DeviceCopyPlan(IReadOnlyList<DeviceCopyItem> Items, int Songs, int SongsAlreadyThere)
{
    public IEnumerable<DeviceCopyItem> ToCopy => Items.Where(i => i.NeedsCopy);
    public long BytesToCopy => ToCopy.Sum(i => i.Size);
    public int FilesToCopy => ToCopy.Count();
}

/// <summary>Kemajuan penyalinan: file ke berapa, byte yang sudah disalin, dan nama file yang sedang disalin.</summary>
public readonly record struct DeviceCopyProgress(int FileNumber, int FileCount, long BytesDone, long BytesTotal, string FileName);

/// <summary>
/// Mengirim lagu ke pemutar portabel atau kartu SD (misalnya drive E:), dengan struktur folder yang sama seperti library:
/// "D:\music\Japan\Yorushika\a.flac" dari folder library "D:\music\Japan" menjadi "E:\Japan\Yorushika\a.flac". Dengan begitu
/// playlist M3U yang ditulis di root perangkat (lihat M3uPlaylist.Export) menemukan salinannya. File .lrc bernama sama ikut
/// disalin. Lagu yang sudah ada dengan ukuran dan waktu ubah yang sama dilewati, dan tidak ada file di perangkat yang dihapus.
/// </summary>
public static class DeviceCopy
{
    // exFAT dan FAT32 menyimpan waktu ubah dengan ketelitian 10 ms sampai 2 detik
    private static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);

    private const int BufferSize = 1 << 20;

    /// <summary>
    /// Tempat salinan sebuah file di <paramref name="destinationRoot"/>: nama folder library-nya, lalu path di dalam folder itu.
    /// File di folder library yang berupa root drive tidak diberi folder tambahan. File di luar library masuk ke folder induknya.
    /// </summary>
    public static string DestinationFor(string source, IReadOnlyList<string> libraryFolders, string destinationRoot)
    {
        string root = LibraryPaths.NormalizeFolder(destinationRoot);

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
        return name.Length > 0 ? Path.Combine(root, name, inside) : Path.Combine(root, inside);
    }

    /// <summary>
    /// Menyusun daftar salinan untuk lagu-lagu ini, berurutan dan tanpa duplikat. Membaca perangkat (ada tidaknya file), jadi
    /// sebaiknya dijalankan di luar UI thread. Lagu yang file-nya hilang dari PC dilewati.
    /// </summary>
    public static DeviceCopyPlan Plan(IEnumerable<string> songPaths, IReadOnlyList<string> libraryFolders, string destinationRoot)
    {
        var items = new List<DeviceCopyItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int songs = 0, alreadyThere = 0;

        foreach (string song in songPaths)
        {
            if (!seen.Add(song) || !File.Exists(song))
                continue;

            string destination = DestinationFor(song, libraryFolders, destinationRoot);
            var item = Item(song, destination);
            items.Add(item);
            songs++;
            if (!item.NeedsCopy)
                alreadyThere++;

            string lyrics = Path.ChangeExtension(song, ".lrc");
            if (seen.Add(lyrics) && File.Exists(lyrics))
                items.Add(Item(lyrics, Path.ChangeExtension(destination, ".lrc")));
        }
        return new DeviceCopyPlan(items, songs, alreadyThere);
    }

    private static DeviceCopyItem Item(string source, string destination)
    {
        var from = new FileInfo(source);
        return new DeviceCopyItem(source, destination, from.Length, NeedsCopy(from, destination));
    }

    /// <summary>
    /// False kalau salinan di perangkat sudah sama: ukurannya sama dan waktu ubahnya sama (CopyAsync menyalin waktu ubahnya),
    /// atau kalau itu file yang sama, misalnya folder library yang memang berada di perangkat.
    /// </summary>
    private static bool NeedsCopy(FileInfo source, string destination)
    {
        if (string.Equals(Path.GetFullPath(source.FullName), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            return false;

        var copy = new FileInfo(destination);
        return !copy.Exists
            || copy.Length != source.Length
            || (copy.LastWriteTimeUtc - source.LastWriteTimeUtc).Duration() > TimeTolerance;
    }

    /// <summary>
    /// Menyalin file yang <see cref="DeviceCopyItem.NeedsCopy"/>. Setiap file ditulis ke file sementara dulu, lalu diganti
    /// namanya, supaya perangkat yang dicabut atau penyalinan yang dibatalkan tidak meninggalkan lagu setengah jadi dengan nama
    /// aslinya. Waktu ubahnya disamakan dengan file aslinya, untuk pengecekan berikutnya.
    /// </summary>
    public static async Task CopyAsync(DeviceCopyPlan plan, IProgress<DeviceCopyProgress>? progress, CancellationToken cancellation)
    {
        var files = plan.ToCopy.ToList();
        long total = files.Sum(f => f.Size), done = 0;
        var buffer = new byte[BufferSize];

        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            string name = Path.GetFileName(file.Source);
            progress?.Report(new DeviceCopyProgress(i + 1, files.Count, done, total, name));

            Directory.CreateDirectory(Path.GetDirectoryName(file.Destination)!);
            string temporary = file.Destination + ".copying";
            try
            {
                await using (var input = new FileStream(file.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                                 BufferSize, useAsync: true))
                await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                                 BufferSize, useAsync: true))
                {
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancellation)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellation);
                        done += read;
                        progress?.Report(new DeviceCopyProgress(i + 1, files.Count, done, total, name));
                    }
                }

                File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(file.Source));
                File.Move(temporary, file.Destination, overwrite: true);
            }
            catch
            {
                TryDelete(temporary);
                throw;
            }
        }
    }

    private static void TryDelete(string path)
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
