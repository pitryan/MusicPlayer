namespace MusicPlayer.Library;

/// <summary>
/// Batas ukuran cover yang tertanam di file lagu. Dekoder FLAC bawaan Windows (Media Foundation, yang dipakai pemutar) menolak
/// FLAC dengan blok gambar 4 MiB atau lebih dengan pesan "The byte stream type is not supported": diukur pada 245 FLAC dengan
/// cover di atas 1 MB, yang cover-nya 3,94 MiB masih bisa diputar dan yang 4,04 MiB tidak, tanpa pengecualian. Cover yang
/// lebih besar dari <see cref="TargetBytes"/> dikecilkan sebelum ditulis, supaya tetap jauh di bawah batas itu.
/// </summary>
public static class CoverLimits
{
    /// <summary>Blok gambar FLAC sebesar ini atau lebih membuat lagunya tidak bisa diputar di Windows.</summary>
    public const long WindowsFlacPictureLimit = 4 * 1024 * 1024;

    /// <summary>Ukuran paling besar cover yang ditulis aplikasi ini; yang lebih besar dikecilkan dulu.</summary>
    public const int TargetBytes = 3 * 1024 * 1024;

    /// <summary>Cover sebesar ini perlu dikecilkan sebelum ditulis ke file.</summary>
    public static bool NeedsShrink(TagPicture picture) => picture.Data.LongLength > TargetBytes;

    /// <summary>
    /// Gambar-gambar ini dengan yang terlalu besar (<see cref="NeedsShrink"/>) diganti hasil <paramref name="shrink"/> (JPEG);
    /// jenis (cover depan, belakang, …), deskripsi, dan urutannya tetap. Null kalau tidak ada yang perlu dikecilkan.
    /// </summary>
    /// <exception cref="InvalidDataException">Ada gambar yang tidak bisa dikecilkan sampai <see cref="TargetBytes"/>.</exception>
    public static async Task<IReadOnlyList<TagPicture>?> ShrinkOversizedAsync(IReadOnlyList<TagPicture> pictures,
        Func<byte[], Task<byte[]?>> shrink)
    {
        if (!pictures.Any(NeedsShrink))
            return null;
        var result = new List<TagPicture>(pictures.Count);
        foreach (var picture in pictures)
        {
            if (!NeedsShrink(picture))
            {
                result.Add(picture);
                continue;
            }
            byte[]? smaller = await shrink(picture.Data).ConfigureAwait(false);
            if (smaller is not { Length: > 0 } || smaller.Length > TargetBytes)
                throw new InvalidDataException("This artwork is too large, and it couldn't be made smaller. Choose a smaller image.");
            result.Add(picture with { Data = smaller, MimeType = "image/jpeg" });
        }
        return result;
    }

    /// <summary>
    /// Ukuran blok gambar terbesar di FLAC ini kalau mencapai <see cref="WindowsFlacPictureLimit"/>, null kalau tidak (atau
    /// file-nya bukan FLAC, tidak terbaca, atau metadata-nya rusak).
    /// </summary>
    public static long? TooLargeToPlay(string path)
    {
        if (!Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            long largest = FlacArtwork.LargestPictureBytes(path);
            return largest >= WindowsFlacPictureLimit ? largest : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}
