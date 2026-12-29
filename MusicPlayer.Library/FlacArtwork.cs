using System.Buffers.Binary;
using System.Text;
using TagLib;

namespace MusicPlayer.Library;

/// <summary>
/// Menjaga batas 24-bit blok FLAC. Beberapa tagger menulis gambar lebih besar dari batas itu dan memotong
/// ukuran pada header. Pemulihan hanya membuang gambar yang memang diminta untuk diganti, pada salinan sementara.
/// </summary>
internal static class FlacArtwork
{
    private const int MaxBlockSize = 0xFFFFFF;
    private sealed record Block(long Offset, long Length, int Type, PictureType PictureType, bool Overflow)
    {
        // Letak dan ukuran data gambar (blok bertipe 6)
        public long DataOffset { get; init; }
        public long DataLength { get; init; }
    }

    /// <summary>
    /// Cari gambar yang akan ditampilkan tanpa memuat isi tag atau gambar lain.
    /// Jika berhasil, stream berada di awal data gambar dan hanya <paramref name="length"/> byte yang boleh dibaca.
    /// </summary>
    public static bool SeekCover(Stream stream, out int length)
    {
        length = 0;
        var blocks = Inspect(stream);
        // Awalan ID3 dapat memuat gambar sendiri. Serahkan pemilihan antar-tag dan file
        // yang perlu pemulihan ke jalur lama, termasuk FLAC tanpa blok PICTURE asli.
        if (blocks.Count == 0 || blocks[0].Offset != 4 || blocks.Any(b => b.Overflow))
            return false;

        var picture = blocks.FirstOrDefault(b => b.Type == 6 && b.PictureType == PictureType.FrontCover)
            ?? blocks.FirstOrDefault(b => b.Type == 6);
        if (picture is null || picture.DataLength == 0)
            return false;

        stream.Position = picture.DataOffset;
        length = checked((int)picture.DataLength);
        return true;
    }

    public static void ValidatePictures(IReadOnlyList<TagPicture>? pictures)
    {
        if (pictures is null) return;
        foreach (var picture in pictures)
        {
            long size = 32L + Encoding.Latin1.GetByteCount(picture.MimeType)
                + Encoding.UTF8.GetByteCount(picture.Description) + picture.Data.LongLength;
            if (size > MaxBlockSize)
                throw new InvalidDataException("This artwork is too large for FLAC (the picture and its description must fit in 16 MiB). Choose a smaller image.");

        }
    }

    /// <summary>
    /// Ukuran metadata FLAC ini (lihat <see cref="FlacMetadataSize"/>), atau null kalau file-nya bukan FLAC. Setiap blok
    /// dihitung beserta header 4 byte-nya.
    /// </summary>
    public static FlacMetadataSize? Measure(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var blocks = Inspect(stream);
        if (blocks.Count == 0)
            return null;
        long Sum(IEnumerable<Block> items) => items.Sum(b => b.Length + 4);
        var pictures = blocks.Where(b => b.Type == 6).ToList();
        var slots = TagEditor.CoverSlots(pictures.Select(b => b.PictureType).ToList());
        return new FlacMetadataSize(
            Total: blocks[^1].Offset + 4 + blocks[^1].Length - blocks[0].Offset,
            Padding: Sum(blocks.Where(b => b.Type == 1)),
            Pictures: Sum(pictures),
            OtherPictures: Sum(pictures.Where((_, i) => !slots[i])),
            Overflow: blocks.Any(b => b.Overflow));
    }

    /// <summary>Total metadata (lihat <see cref="Measure"/>); <see cref="long.MaxValue"/> kalau tidak bisa diukur.</summary>
    public static long MetadataBytes(string path)
    {
        try
        {
            return Measure(path)?.Total ?? 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return long.MaxValue;
        }
    }

    public static void CheckReadable(string path)
    {
        using var stream = System.IO.File.OpenRead(path);
        if (Inspect(stream).Any(b => b.Overflow))
            throw new InvalidDataException("The embedded FLAC artwork exceeds the 16 MiB limit and has an invalid block length. Use Change Artwork to replace it with a smaller image.");
    }

    /// <summary>
    /// Menyiapkan salinan sementara sebelum TagLib menulis gambar: blok gambar yang benar-benar diganti (yang tidak ditulis lagi
    /// apa adanya), beserta padding, dibuang lebih dulu. TagLib menyisakan ruang gambar lama sebagai satu blok padding, yang
    /// rusak kalau lebih dari 16 MiB (batas ukuran blok FLAC), misalnya saat beberapa cover besar diganti sekaligus. Gambar
    /// yang melewati batas itu juga dibuang di sini, kalau memang diganti. True kalau cover depan dibuang untuk
    /// <paramref name="frontCoverOnly"/>: gambar lain yang tersisa semuanya dipertahankan (lihat Apply).
    /// </summary>
    public static bool PrepareForWrite(string temporary, IReadOnlyList<TagPicture>? pictures, bool frontCoverOnly)
    {
        using var stream = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var blocks = Inspect(stream);

        bool hasFront = blocks.Any(b => b.Type == 6 && b.PictureType == PictureType.FrontCover);
        bool Replaced(Block b) => pictures is not null && (!frontCoverOnly
            || b.PictureType == PictureType.FrontCover || (!hasFront && b.PictureType == PictureType.Other));
        if (blocks.Any(b => b.Overflow && !Replaced(b)))
            throw new InvalidDataException("The FLAC contains oversized artwork that this edit would preserve. It cannot be safely kept; the original file has not been changed.");
        if (pictures is null)
            return false;

        // Gambar yang ditulis lagi persis sama (daftar gambar lengkap) dibiarkan, beserta lebar dan tingginya
        bool WrittenAgain(Block b) => !frontCoverOnly && !b.Overflow && pictures.Any(p => p.Data.LongLength == b.DataLength && SameData(stream, b, p.Data));
        var removed = blocks.Where(b => b.Type == 6 && Replaced(b) && !WrittenAgain(b)).ToList();
        if (removed.Count == 0)
            return false;

        // Inspect sudah memeriksa seluruh rantai metadata, batas gambar, dan awal audio sebelum satu byte ditulis.
        var kept = blocks.Where(b => !removed.Contains(b) && b.Type != 1).ToList();
        RetainBlocks(stream, blocks, kept);
        return frontCoverOnly;
    }

    private static bool SameData(Stream stream, Block block, byte[] data)
    {
        var bytes = new byte[data.Length];
        stream.Position = block.DataOffset;
        stream.ReadExactly(bytes);
        return bytes.AsSpan().SequenceEqual(data);
    }

    /// <summary>
    /// TagLib menyisakan ruang cover lama sebagai padding. Setelah artwork ditulis, buang ruang itu dari salinan
    /// sementara agar file mengecil dan decoder tidak perlu melewati metadata kosong berukuran besar.
    /// </summary>
    public static void RemovePadding(string temporary)
    {
        using var stream = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var blocks = Inspect(stream);
        if (blocks.Any(b => b.Overflow)) throw Invalid();
        var kept = blocks.Where(b => b.Type != 1).ToList();
        if (kept.Count != blocks.Count)
            RetainBlocks(stream, blocks, kept);
    }

    /// <summary>
    /// Menulis <paramref name="destination"/> berisi <paramref name="source"/> tanpa blok padding: awalan (ID3 dan
    /// "fLaC"), blok metadata lain, dan audio disalin apa adanya. Sekali baca dan sekali tulis, tanpa menggeser isi file.
    /// </summary>
    public static void CopyWithoutPadding(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        var blocks = Inspect(input);
        if (blocks.Count == 0 || blocks.Any(b => b.Overflow)) throw Invalid();
        var kept = blocks.Where(b => b.Type != 1).ToList();
        long audioStart = blocks[^1].Offset + 4 + blocks[^1].Length;

        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[256 * 1024];
        CopyRange(input, 0, blocks[0].Offset, output, buffer);
        for (int i = 0; i < kept.Count; i++)
        {
            var block = kept[i];
            input.Position = block.Offset;
            int header = input.ReadByte();
            output.WriteByte((byte)((header & 0x7F) | (i == kept.Count - 1 ? 0x80 : 0)));
            CopyRange(input, block.Offset + 1, block.Length + 3, output, buffer);
        }
        CopyRange(input, audioStart, input.Length - audioStart, output, buffer);
    }

    /// <summary>
    /// Isi kedua file sama kalau padding-nya diabaikan: awalan, setiap blok metadata selain padding (jenis dan isinya),
    /// dan audio sampai byte terakhir. Dipakai untuk memastikan salinan tanpa padding tidak mengubah apa pun.
    /// </summary>
    public static bool SameExceptPadding(string first, string second)
    {
        using var a = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var b = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.Read);
        var blocksA = Inspect(a);
        var blocksB = Inspect(b);
        if (blocksA.Count == 0 || blocksB.Count == 0 || blocksA.Any(x => x.Overflow) || blocksB.Any(x => x.Overflow))
            return false;
        var keptA = blocksA.Where(x => x.Type != 1).ToList();
        var keptB = blocksB.Where(x => x.Type != 1).ToList();
        if (keptA.Count != keptB.Count || blocksA[0].Offset != blocksB[0].Offset
            || !RangesEqual(a, 0, b, 0, blocksA[0].Offset))
            return false;
        for (int i = 0; i < keptA.Count; i++)
        {
            if (keptA[i].Type != keptB[i].Type || keptA[i].Length != keptB[i].Length
                || !RangesEqual(a, keptA[i].Offset + 4, b, keptB[i].Offset + 4, keptA[i].Length))
                return false;
        }
        long audioA = blocksA[^1].Offset + 4 + blocksA[^1].Length;
        long audioB = blocksB[^1].Offset + 4 + blocksB[^1].Length;
        return a.Length - audioA == b.Length - audioB && RangesEqual(a, audioA, b, audioB, a.Length - audioA);
    }

    private static void CopyRange(Stream input, long start, long length, Stream output, byte[] buffer)
    {
        input.Position = start;
        while (length > 0)
        {
            int count = (int)Math.Min(length, buffer.Length);
            input.ReadExactly(buffer.AsSpan(0, count));
            output.Write(buffer.AsSpan(0, count));
            length -= count;
        }
    }

    private static bool RangesEqual(Stream a, long startA, Stream b, long startB, long length)
    {
        byte[] bufferA = new byte[256 * 1024];
        byte[] bufferB = new byte[256 * 1024];
        a.Position = startA;
        b.Position = startB;
        while (length > 0)
        {
            int count = (int)Math.Min(length, bufferA.Length);
            a.ReadExactly(bufferA.AsSpan(0, count));
            b.ReadExactly(bufferB.AsSpan(0, count));
            if (!bufferA.AsSpan(0, count).SequenceEqual(bufferB.AsSpan(0, count)))
                return false;
            length -= count;
        }
        return true;
    }

    private static void RetainBlocks(Stream stream, IReadOnlyList<Block> blocks, IReadOnlyList<Block> kept)
    {
        long audioStart = blocks[^1].Offset + 4 + blocks[^1].Length;
        byte[] buffer = new byte[64 * 1024];
        long destination = blocks[0].Offset;
        for (int i = 0; i < kept.Count; i++)
        {
            var block = kept[i];
            CopyWithin(stream, block.Offset, destination, block.Length + 4, buffer);
            stream.Position = destination;
            stream.WriteByte((byte)(block.Type | (i == kept.Count - 1 ? 0x80 : 0)));
            destination += block.Length + 4;
        }
        long audioLength = stream.Length - audioStart;
        CopyWithin(stream, audioStart, destination, audioLength, buffer);
        stream.SetLength(destination + audioLength);
    }

    private static void CopyWithin(Stream stream, long source, long destination, long length, byte[] buffer)
    {
        if (source == destination) return;
        while (length > 0)
        {
            int count = (int)Math.Min(length, buffer.Length);
            stream.Position = source;
            stream.ReadExactly(buffer.AsSpan(0, count));
            stream.Position = destination;
            stream.Write(buffer.AsSpan(0, count));
            source += count;
            destination += count;
            length -= count;
        }
    }

    private static InvalidDataException Invalid() => new(
        "The FLAC artwork or metadata is damaged and cannot be safely replaced. The original file has not been changed.");

    private static List<Block> Inspect(Stream stream)
    {
        try
        {
            Span<byte> header = stackalloc byte[4];
            if (stream.Read(header) != 4) return [];
            // FLAC dengan awalan ID3 tetap didukung; awalan dipertahankan saat pemulihan.
            if (header[..3].SequenceEqual("ID3"u8))
            {
                Span<byte> rest = stackalloc byte[6];
                stream.ReadExactly(rest);
                if ((rest[2] | rest[3] | rest[4] | rest[5]) >= 128) throw Invalid();
                long id3Size = (rest[2] << 21) | (rest[3] << 14) | (rest[4] << 7) | rest[5];
                stream.Position = 10 + id3Size;
                stream.ReadExactly(header);
            }
            if (!header.SequenceEqual("fLaC"u8)) return []; // jenis lain ditangani TagLib

            var blocks = new List<Block>();
            bool last;
            do
            {
                long offset = stream.Position;
                stream.ReadExactly(header);
                last = (header[0] & 128) != 0;
                int type = header[0] & 127;
                long declared = (header[1] << 16) | (header[2] << 8) | header[3];
                if (type == 127 || (blocks.Count == 0 ? type != 0 || declared != 34 : type == 0)
                    || blocks.Count >= 65536 || declared > stream.Length - stream.Position)
                    throw Invalid();

                long length = declared;
                PictureType pictureType = PictureType.Other;
                bool overflow = false;
                long pictureData = 0, pictureLength = 0;
                if (type == 6)
                {
                    long start = stream.Position;
                    long end = start + declared;
                    pictureType = (PictureType)ReadUInt(stream, end);
                    uint mimeLength = ReadUInt(stream, end);
                    if (mimeLength > end - stream.Position) throw Invalid();
                    bool jpeg = false, png = false;
                    if (mimeLength is 9 or 10)
                    {
                        byte[] mime = new byte[mimeLength];
                        stream.ReadExactly(mime);
                        jpeg = mime.AsSpan().SequenceEqual("image/jpeg"u8);
                        png = mime.AsSpan().SequenceEqual("image/png"u8);
                    }
                    else stream.Position += mimeLength;
                    uint descriptionLength = ReadUInt(stream, end);
                    if (descriptionLength > end - stream.Position) throw Invalid();
                    stream.Position += descriptionLength;
                    for (int i = 0; i < 4; i++) ReadUInt(stream, end); // lebar, tinggi, depth, palette
                    uint dataLength = ReadUInt(stream, end);
                    long dataStart = stream.Position;
                    (pictureData, pictureLength) = (dataStart, dataLength);
                    length = dataStart - start + dataLength;
                    if (length != declared)
                    {
                        // Tidak mencari sync secara heuristik. Hanya overflow 24-bit dengan ukuran internal yang
                        // tepat, penanda awal/akhir gambar, dan rantai metadata/audio yang dapat ditelusuri.
                        if (length <= MaxBlockSize || (length & MaxBlockSize) != declared
                            || length > stream.Length - start
                            || !HasImageBoundaries(stream, dataStart, dataLength, jpeg, png))
                            throw Invalid();
                        overflow = true;
                    }
                }
                blocks.Add(new(offset, length, type, pictureType, overflow) { DataOffset = pictureData, DataLength = pictureLength });
                stream.Position = offset + 4 + length;
            } while (!last);

            // FLAC sync dan bit reserved: mencegah batas gambar yang salah memotong awal audio.
            if (stream.ReadByte() != 0xFF || (stream.ReadByte() & 0xFE) != 0xF8) throw Invalid();
            return blocks;
        }
        catch (EndOfStreamException) { throw Invalid(); }
    }

    private static bool HasImageBoundaries(Stream stream, long start, long length, bool jpeg, bool png)
    {
        Span<byte> bytes = stackalloc byte[12];
        stream.Position = start;
        if (jpeg && length >= 5)
        {
            stream.ReadExactly(bytes[..3]);
            if (bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[2] != 0xFF) return false;
            stream.Position = start + length - 2;
            return stream.ReadByte() == 0xFF && stream.ReadByte() == 0xD9;
        }
        if (png && length >= 20)
        {
            stream.ReadExactly(bytes[..8]);
            if (!bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return false;
            stream.Position = start + length - 12;
            stream.ReadExactly(bytes);
            // Chunk IEND kosong beserta CRC bakunya; bukan sekadar mencari huruf IEND di isi gambar.
            return bytes.SequenceEqual(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 });
        }
        return false;
    }

    private static uint ReadUInt(Stream stream, long end)
    {
        if (end - stream.Position < 4) throw Invalid();
        Span<byte> bytes = stackalloc byte[4];
        stream.ReadExactly(bytes);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }
}
