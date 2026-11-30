using System.Text;

namespace MusicPlayer.Library;

/// <summary>
/// Ukuran metadata sebuah FLAC, semuanya beserta header blok 4 byte: <paramref name="Total"/> semua blok metadata (dari
/// sesudah "fLaC" sampai awal audio), <paramref name="Padding"/> ruang kosong, <paramref name="Pictures"/> semua blok gambar,
/// dan <paramref name="OtherPictures"/> blok gambar selain cover depan (yang tetap ada kalau hanya cover depan yang diganti).
/// <paramref name="Overflow"/>: ada gambar yang melewati batas blok 16 MiB (diperbaiki lewat Change Artwork).
/// </summary>
public sealed record FlacMetadataSize(long Total, long Padding, long Pictures, long OtherPictures, bool Overflow);

/// <summary>
/// Batas ukuran metadata FLAC agar lagunya bisa diputar di Windows. Dekoder FLAC bawaan Windows (Media Foundation, yang
/// dipakai pemutar) menolak FLAC yang semua blok metadata-nya (gambar, tag, padding, beserta header-nya) lebih dari 4 MiB,
/// dengan pesan "The byte stream type is not supported". Diukur dengan dekoder itu: tepat 4.194.304 byte masih bisa diputar,
/// satu byte lagi tidak, apa pun jenis bloknya. Cover di library jarang sebesar itu, kecuali yang beresolusi tinggi.
/// </summary>
public static class CoverLimits
{
    /// <summary>Total metadata FLAC paling besar yang masih bisa diputar di Windows.</summary>
    public const long WindowsFlacMetadataLimit = 4 * 1024 * 1024;

    /// <summary>Satu cover yang ditulis ke FLAC paling besar segini; yang lebih besar dikecilkan dulu.</summary>
    public const int PictureTargetBytes = 3 * 1024 * 1024;

    // Ruang cadangan untuk tag yang ikut berubah (lirik, MusicBrainz) di penulisan yang sama
    private const long Margin = 64 * 1024;

    // Gambar tidak dikecilkan lebih kecil dari ini
    private const int MinimumPictureBytes = 100 * 1024;

    /// <summary>
    /// Ukuran metadata FLAC ini kalau terlalu besar untuk diputar di Windows, null kalau tidak (atau file-nya bukan FLAC, tidak
    /// terbaca, metadata-nya rusak, atau gambarnya melewati batas 16 MiB: yang itu diperbaiki lewat Change Artwork).
    /// </summary>
    public static FlacMetadataSize? TooLargeToPlay(string path)
    {
        if (!IsFlac(path))
            return null;
        try
        {
            return FlacArtwork.Measure(path) is { Overflow: false } size && size.Total > WindowsFlacMetadataLimit ? size : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Ukuran metadata FLAC ini, atau null kalau bukan FLAC, tidak terbaca, atau metadata-nya rusak.</summary>
    public static FlacMetadataSize? Measure(string path)
    {
        if (!IsFlac(path))
            return null;
        try
        {
            return FlacArtwork.Measure(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Lagu ini bisa diputar lagi hanya dengan membuang padding-nya (tanpa mengubah gambar).</summary>
    public static bool FitsWithoutPadding(FlacMetadataSize size) => size.Total - size.Padding <= WindowsFlacMetadataLimit;

    /// <summary>
    /// Ruang untuk gambar baru (semua blok gambar, beserta header-nya) saat gambar file ini ditulis ulang: batasnya dikurangi
    /// tag dan blok lain yang tetap ada, dan gambar lain yang tetap ada kalau hanya cover depan yang diganti. Padding dibuang
    /// saat gambar ditulis (TagEditor.Write), jadi tidak dihitung.
    /// </summary>
    public static long PictureBudget(FlacMetadataSize size, bool frontCoverOnly) =>
        WindowsFlacMetadataLimit - Margin - (size.Total - size.Padding - size.Pictures) - (frontCoverOnly ? size.OtherPictures : 0);

    public static bool IsFlac(string path) => Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ukuran blok gambar ini di FLAC, beserta header-nya.</summary>
    public static long BlockBytes(TagPicture picture) =>
        4 + 32 + Encoding.Latin1.GetByteCount(picture.MimeType) + Encoding.UTF8.GetByteCount(picture.Description) + picture.Data.LongLength;

    /// <summary>
    /// Gambar-gambar ini, dikecilkan seperlunya supaya muat di FLAC: setiap gambar paling besar <see cref="PictureTargetBytes"/>,
    /// dan semuanya bersama paling besar <paramref name="budget"/> (lihat <see cref="PictureBudget"/>); yang terbesar dikecilkan
    /// lebih dulu, selalu dari gambar aslinya. Jenis (cover depan, belakang, …), deskripsi, dan urutan tetap; gambar yang tidak
    /// perlu dikecilkan tidak berubah. Null kalau semuanya sudah muat.
    /// </summary>
    /// <param name="shrink">Gambar baru (JPEG) paling besar sekian byte, atau null kalau tidak bisa.</param>
    /// <exception cref="InvalidDataException">Gambarnya tidak bisa dibuat cukup kecil.</exception>
    public static async Task<IReadOnlyList<TagPicture>?> ShrinkToFitAsync(IReadOnlyList<TagPicture> pictures, long budget,
        Func<byte[], int, Task<byte[]?>> shrink)
    {
        var originals = pictures.ToList();
        var result = pictures.ToList();
        bool changed = false;

        async Task<bool> ShrinkAsync(int index, long maxBytes)
        {
            int target = (int)Math.Max(MinimumPictureBytes, Math.Min(maxBytes, PictureTargetBytes));
            if (target >= result[index].Data.Length)
                return false;
            byte[]? smaller = await shrink(originals[index].Data, target).ConfigureAwait(false);
            if (smaller is not { Length: > 0 } || smaller.Length > target || smaller.Length >= result[index].Data.Length)
                return false;
            result[index] = originals[index] with { Data = smaller, MimeType = "image/jpeg" };
            changed = true;
            return true;
        }

        for (int i = 0; i < result.Count; i++)
        {
            if (result[i].Data.Length > PictureTargetBytes && !await ShrinkAsync(i, PictureTargetBytes).ConfigureAwait(false))
                throw new InvalidDataException("This artwork is too large, and it couldn't be made smaller. Choose a smaller image.");
        }

        var tried = new HashSet<int>();
        long Total() => result.Sum(BlockBytes);
        while (Total() > budget)
        {
            // Gambar terbesar yang belum dicoba dikecilkan sebanyak kelebihannya
            int largest = Enumerable.Range(0, result.Count).Where(i => !tried.Contains(i))
                .OrderByDescending(i => result[i].Data.Length).DefaultIfEmpty(-1).First();
            if (largest < 0)
                throw new InvalidDataException(budget <= 0
                    ? "This song's other tags are too large for Windows to play it, so its cover art can't fit."
                    : "This artwork is too large for Windows to play the song, and it couldn't be made smaller. Choose a smaller image.");
            tried.Add(largest);
            await ShrinkAsync(largest, result[largest].Data.Length - (Total() - budget)).ConfigureAwait(false);
        }
        return changed ? result : null;
    }
}
