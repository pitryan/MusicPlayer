namespace MusicPlayer.Library;

/// <summary>
/// Memeriksa apakah TagLib bisa membaca seluruh tag ID3v2 di awal file (MP3, AAC). TagLib berhenti tanpa pesan di frame
/// pertama yang header-nya tidak bisa dibacanya: ukuran frame ID3v2.4 yang tidak ditulis sebagai syncsafe (bug iTunes lama
/// yang juga ditangani mutagen dan TagLib C++), atau ID frame yang tidak sah ("Tit2", "TT2 "). Semua frame setelahnya, juga
/// sisa gambar cover, terbaca kosong; kalau tag seperti itu disimpan, frame tersebut hilang dari file.
/// </summary>
public static class Id3TagCheck
{
    // Tag sebesar ini tidak diperiksa (tidak pernah dibuat tagger biasa); TagLib juga membacanya sekaligus
    private const int MaximumTagBytes = 64 * 1024 * 1024;

    /// <summary>
    /// False kalau file dimulai dengan tag ID3v2.3 atau v2.4 yang tidak terbaca utuh oleh TagLib. True untuk file tanpa tag
    /// ID3v2 di awal (FLAC, M4A, WAV yang tag-nya ada di chunk sendiri), ID3v2.2, dan ID3v2.3 dengan unsynchronisation di
    /// seluruh tag (frame-nya tidak bisa dijalani tanpa membalik unsynchronisation dulu).
    /// </summary>
    public static bool ReadsCompletely(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> header = stackalloc byte[10];
        if (stream.ReadAtLeast(header, 10, throwOnEndOfStream: false) < 10 || header[0] != 'I' || header[1] != 'D' || header[2] != '3')
            return true;
        byte major = header[3], flags = header[5];
        if (major is not (3 or 4) || (major == 3 && (flags & 0x80) != 0) || !SyncSafe(header[6..10], out int size))
            return true;
        if (size > MaximumTagBytes)
            return true;

        var body = new byte[size];
        // Tag yang lebih panjang dari file-nya: TagLib membaca sisanya sebagai kosong
        if (stream.ReadAtLeast(body, size, throwOnEndOfStream: false) < size)
            return false;
        return FramesReadCompletely(body, major, (flags & 0x40) != 0);
    }

    /// <summary>Menjalani frame di isi tag (tanpa header 10 byte) dengan aturan yang sama seperti TagLib.</summary>
    internal static bool FramesReadCompletely(ReadOnlySpan<byte> body, byte major, bool extendedHeader)
    {
        int position = 0;
        if (extendedHeader)
        {
            if (body.Length < 4)
                return false;
            // v2.4: ukuran syncsafe, termasuk 4 byte ukurannya sendiri; v2.3: ukuran biasa, tanpa 4 byte itu
            int extended;
            if (major == 4)
            {
                if (!SyncSafe(body[..4], out extended))
                    return false;
            }
            else
            {
                extended = BigEndian(body[..4]) + 4;
            }
            if (extended < 4 || extended > body.Length)
                return false;
            position = extended;
        }

        while (position + 10 <= body.Length)
        {
            // Padding: TagLib berhenti di sini, jadi sisanya harus benar-benar kosong. Ukuran frame yang salah sering
            // mendarat di tengah data gambar yang berisi nol, dengan frame lain setelahnya.
            if (body[position] == 0)
                return !body[position..].ContainsAnyExcept((byte)0);
            for (int i = 0; i < 4; i++)
            {
                byte c = body[position + i];
                if (c is not (>= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'))
                    return false;
            }
            int frameSize;
            if (major == 4)
            {
                if (!SyncSafe(body.Slice(position + 4, 4), out frameSize))
                    return false;
            }
            else
            {
                frameSize = BigEndian(body.Slice(position + 4, 4));
                if (frameSize < 0)
                    return false;
            }
            if ((long)position + 10 + frameSize > body.Length)
                return false;
            position += 10 + frameSize;
        }
        // Kurang dari satu header frame tersisa: TagLib juga tidak membacanya, dan tidak ada frame yang bisa hilang
        return true;
    }

    private static bool SyncSafe(ReadOnlySpan<byte> bytes, out int value)
    {
        value = 0;
        foreach (byte b in bytes)
        {
            if (b >= 0x80)
                return false;
            value = (value << 7) | b;
        }
        return true;
    }

    private static int BigEndian(ReadOnlySpan<byte> bytes) => (bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3];
}
