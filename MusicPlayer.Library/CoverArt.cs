using System.Buffers;

namespace MusicPlayer.Library;

/// <summary>
/// Mengambil gambar cover sebuah lagu: dari tag lebih dulu, kalau tidak ada
/// dari file gambar di folder albumnya (cover.jpg, folder.jpg, dan sebagainya).
/// </summary>
public static class CoverArt
{
    private static readonly string[] FolderImageNames = ["cover", "folder", "front", "album"];
    internal static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];
    // Empat pemuatan paralel di ArtworkCache. Pool ini hanya menyimpan buffer kerja,
    // bukan gambar per lagu, dan tidak tumbuh mengikuti ukuran gambar atau jumlah album.
    private const int CopyBufferSize = 256 * 1024;
    private static readonly ArrayPool<byte> CopyBuffers = ArrayPool<byte>.Create(CopyBufferSize, 4);

    /// <summary>Mengembalikan isi file gambar, atau null kalau lagu ini tidak punya cover.</summary>
    public static byte[]? TryRead(string trackPath)
    {
        using var source = OpenFlacCover(trackPath, out int length);
        if (source is null)
            return ReadWithTagLibOrFolder(trackPath);

        try
        {
            byte[] bytes = GC.AllocateUninitializedArray<byte>(length);
            source.ReadExactly(bytes);
            return bytes;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Salin cover ke stream milik pemanggil, tanpa membuat array sebesar gambar untuk FLAC.
    /// Jika penyalinan gagal, buang hasil parsial di tujuan.
    /// </summary>
    public static bool TryCopyTo(string trackPath, Stream destination)
    {
        using var source = OpenFlacCover(trackPath, out int remaining);
        if (source is null)
        {
            if (ReadWithTagLibOrFolder(trackPath) is not { } bytes)
                return false;
            destination.Write(bytes, 0, bytes.Length);
            return true;
        }

        byte[] buffer = CopyBuffers.Rent(Math.Min(remaining, CopyBufferSize));
        try
        {
            while (remaining > 0)
            {
                int count = Math.Min(remaining, buffer.Length);
                source.ReadExactly(buffer, 0, count);
                destination.Write(buffer, 0, count);
                remaining -= count;
            }
            return true;
        }
        finally
        {
            CopyBuffers.Return(buffer);
        }
    }

    private static FileStream? OpenFlacCover(string path, out int length)
    {
        length = 0;
        FileStream? stream = null;
        try
        {
            if (!CoverLimits.IsFlac(path))
                return null;
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (FlacArtwork.SeekCover(stream, out length))
                return stream;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            // Format lain, file rusak atau file yang sedang diganti tetap memakai jalur cadangan.
        }
        stream?.Dispose();
        return null;
    }

    private static byte[]? ReadWithTagLibOrFolder(string trackPath)
    {
        if (ReadEmbedded(trackPath) is { } embedded)
            return embedded;

        try
        {
            return ReadFolderImage(Path.GetDirectoryName(trackPath));
        }
        catch (Exception)
        {
            return null; // folder tidak bisa dibaca
        }
    }

    /// <summary>
    /// Lagu ini punya cover di tag-nya sendiri, jadi gambar di folder albumnya tidak pernah dipakai untuk lagu ini
    /// (aturan yang sama dengan <see cref="TryRead"/>). Tag yang tidak bisa dibaca dihitung tidak punya.
    /// </summary>
    internal static bool HasEmbedded(string trackPath)
    {
        using var source = OpenFlacCover(trackPath, out _);
        return source is not null || ReadEmbedded(trackPath) is not null;
    }

    private static byte[]? ReadEmbedded(string trackPath)
    {
        try
        {
            using var file = TagLib.File.Create(trackPath);
            var pictures = file.Tag.Pictures;
            if (pictures is { Length: > 0 })
            {
                var front = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pictures[0];
                return front.Data.Data;
            }
        }
        catch (Exception)
        {
            // Tag tidak bisa dibaca: lanjut mencari gambar di folder
        }
        return null;
    }

    private static byte[]? ReadFolderImage(string? folder)
    {
        if (folder is null || !Directory.Exists(folder))
            return null;

        // 1. Nama yang umum dipakai untuk cover album
        foreach (string name in FolderImageNames)
        {
            foreach (string extension in ImageExtensions)
            {
                string candidate = Path.Combine(folder, name + extension);
                if (File.Exists(candidate))
                    return File.ReadAllBytes(candidate);
            }
        }

        // 2. Kalau di folder itu hanya ada satu gambar, hampir pasti itu cover-nya
        var images = Directory.EnumerateFiles(folder)
            .Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Take(2)
            .ToList();

        return images.Count == 1 ? File.ReadAllBytes(images[0]) : null;
    }
}
