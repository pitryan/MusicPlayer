using System.Buffers.Binary;

namespace MusicPlayer.Library.Tests;

/// <summary>
/// FLAC yang metadata-nya terlalu besar untuk diputar di Windows (CoverLimits): dikenali dari total semua blok metadata,
/// tidak pernah dibuat oleh editor, dan bisa diperbaiki dengan mengecilkan gambar seperlunya tanpa mengubah yang lain.
/// </summary>
public sealed class CoverLimitsTests : IDisposable
{
    private const int MiB = 1024 * 1024;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MusicPlayer.Tests", Guid.NewGuid().ToString("N"));

    public CoverLimitsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void TheTotalOfAllMetadataCounts_NotTheLargestPicture()
    {
        string twoMedium = Flac("two.flac", Jpeg(2 * MiB + 100_000), back: Jpeg(2 * MiB));
        string oneLarge = Flac("large.flac", Jpeg(4 * MiB + 100));
        string fits = Flac("fits.flac", Jpeg(3 * MiB));
        string padding = Flac("padding.flac", Jpeg(1 * MiB));
        AddPadding(padding, 4 * MiB);

        Assert.NotNull(CoverLimits.TooLargeToPlay(twoMedium));
        Assert.NotNull(CoverLimits.TooLargeToPlay(oneLarge));
        Assert.Null(CoverLimits.TooLargeToPlay(fits));
        Assert.True(CoverLimits.FitsWithoutPadding(CoverLimits.TooLargeToPlay(padding)!));
        Assert.False(CoverLimits.FitsWithoutPadding(CoverLimits.TooLargeToPlay(twoMedium)!));
        Assert.Null(CoverLimits.TooLargeToPlay(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.mp3")));
    }

    [Fact]
    public void LibraryHealth_ListsSongsThatCantPlay_AndWhichOnlyNeedTheirPaddingRemoved()
    {
        string covers = Flac("covers.flac", Jpeg(5 * MiB));
        string padding = Flac("padding.flac", Jpeg(1024));
        AddPadding(padding, 5 * MiB);
        Flac("fine.flac", Jpeg(1024));

        var report = LibraryHealth.Scan([_root]);

        Assert.Equal([(covers, false), (padding, true)], report.LargeCovers.Select(c => (c.Path, c.PaddingOnly)));
    }

    [Fact]
    public void EditThatWouldMakeAPlayableSongUnplayable_IsRefused_AndTheFileIsUnchanged()
    {
        // Cover depan dan belakang yang masing-masing tidak besar, tapi bersama lebih dari 4 MiB
        string path = Flac("song.flac", Jpeg(500_000), back: Jpeg(1_500_000));
        byte[] before = File.ReadAllBytes(path);

        var ex = Assert.Throws<InvalidDataException>(() => TagEditor.Write(path, new Dictionary<string, string>(),
            [new TagPicture(TagLib.PictureType.FrontCover, "image/jpeg", Jpeg(3 * MiB))], frontCoverOnly: true));

        Assert.Contains("4 MB", ex.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void TagEditsOnASongThatIsAlreadyTooLarge_StillWork()
    {
        string path = Flac("song.flac", Jpeg(5 * MiB));

        TagEditor.Write(path, new Dictionary<string, string> { ["title"] = "New" });

        Assert.Equal("New", TagEditor.Read(path).Get("title"));
    }

    [Fact]
    public async Task Pictures_AreShrunkOnlyAsMuchAsNeeded_LargestFirst_KeepingTypeDescriptionAndOrder()
    {
        var pictures = new List<TagPicture>
        {
            new(TagLib.PictureType.FrontCover, "image/png", Jpeg(2 * MiB), "front"),
            new(TagLib.PictureType.BackCover, "image/jpeg", Jpeg(200_000), "back"),
        };
        var asked = new List<(int Original, int Max)>();

        var result = await CoverLimits.ShrinkToFitAsync(pictures, budget: 1 * MiB, (data, max) =>
        {
            asked.Add((data.Length, max));
            return Task.FromResult<byte[]?>(Jpeg(max - 1000));
        });

        Assert.NotNull(result);
        Assert.Equal((TagLib.PictureType.FrontCover, "image/jpeg", "front"), (result[0].Type, result[0].MimeType, result[0].Description));
        Assert.Same(pictures[1], result[1]); // yang kecil tidak disentuh
        Assert.True(result.Sum(CoverLimits.BlockBytes) <= 1 * MiB);
        Assert.Equal(2 * MiB, Assert.Single(asked).Original); // dikecilkan dari gambar aslinya, sekali
    }

    [Fact]
    public async Task EveryPictureIsKeptUnder3MiB_EvenWhenTheBudgetIsLarger()
    {
        var pictures = new List<TagPicture> { new(TagLib.PictureType.FrontCover, "image/jpeg", Jpeg(3 * MiB + 1)) };

        var result = await CoverLimits.ShrinkToFitAsync(pictures, budget: long.MaxValue, (_, max) => Task.FromResult<byte[]?>(Jpeg(max)));

        Assert.Equal(CoverLimits.PictureTargetBytes, Assert.Single(result!).Data.Length);
        Assert.Null(await CoverLimits.ShrinkToFitAsync([new(TagLib.PictureType.FrontCover, "image/jpeg", Jpeg(1000))], 1 * MiB,
            (_, _) => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task PicturesThatCantBeMadeSmallEnough_AreAnError()
    {
        var pictures = new List<TagPicture> { new(TagLib.PictureType.FrontCover, "image/jpeg", Jpeg(2 * MiB)) };

        await Assert.ThrowsAsync<InvalidDataException>(() => CoverLimits.ShrinkToFitAsync(pictures, 1 * MiB, (_, _) => Task.FromResult<byte[]?>(null)));
        await Assert.ThrowsAsync<InvalidDataException>(() => CoverLimits.ShrinkToFitAsync(pictures, 0, (_, max) => Task.FromResult<byte[]?>(Jpeg(max))));
    }

    [Fact]
    public async Task FixingASong_MakesItPlayable_AndKeepsTheOtherPictureExactly()
    {
        string path = Flac("song.flac", Jpeg(3 * MiB), back: Jpeg(2 * MiB), backWidth: 500);
        var size = CoverLimits.TooLargeToPlay(path)!;
        var pictures = TagEditor.Read(path).Pictures;

        var fitted = await CoverLimits.ShrinkToFitAsync(pictures, CoverLimits.PictureBudget(size, frontCoverOnly: false),
            (data, max) => Task.FromResult<byte[]?>(Jpeg(Math.Min(max, data.Length / 2))));
        TagEditor.Write(path, new Dictionary<string, string>(), fitted);

        Assert.Null(CoverLimits.TooLargeToPlay(path));
        using var file = TagLib.File.Create(path);
        Assert.Equal([TagLib.PictureType.FrontCover, TagLib.PictureType.BackCover], file.Tag.Pictures.Select(p => p.Type));
        Assert.Equal(2 * MiB, file.Tag.Pictures[1].Data.Count);
        Assert.Equal(500, ((TagLib.Flac.Picture)file.Tag.Pictures[1]).Width); // gambar yang tidak diganti tetap apa adanya
        Assert.Equal("Title", file.Tag.Title);
    }

    /// <summary>FLAC hening dengan judul dan cover depan (dan belakang) sebesar ini, ditulis lewat TagLib langsung.</summary>
    private string Flac(string name, byte[] front, byte[]? back = null, int backWidth = 0)
    {
        string path = Path.Combine(_root, name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.flac"), path);
        using var file = TagLib.File.Create(path);
        file.Tag.Title = "Title";
        var pictures = new List<TagLib.IPicture>
        {
            new TagLib.Picture(new TagLib.ByteVector(front)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/jpeg" },
        };
        if (back is not null)
        {
            pictures.Add(new TagLib.Flac.Picture(new TagLib.Picture(new TagLib.ByteVector(back)) { Type = TagLib.PictureType.BackCover, MimeType = "image/jpeg" })
            {
                Width = backWidth,
                Height = backWidth,
                ColorDepth = 24,
            });
        }
        file.Tag.Pictures = pictures.ToArray();
        file.Save();
        return path;
    }

    /// <summary>Menambahkan blok padding sebesar ini di akhir metadata (seperti tagger yang menyisakan ruang).</summary>
    private static void AddPadding(string path, int size)
    {
        byte[] data = File.ReadAllBytes(path);
        int position = 4, last;
        do
        {
            last = position;
            int length = (data[position + 1] << 16) | (data[position + 2] << 8) | data[position + 3];
            position += 4 + length;
        } while ((data[last] & 0x80) == 0);

        var output = new List<byte>(data[..position]);
        output[last] = (byte)(output[last] & 0x7F);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, size & 0xFFFFFF);
        header[0] = 0x81; // padding, blok terakhir
        output.AddRange(header);
        output.AddRange(new byte[size]);
        output.AddRange(data[position..]);
        File.WriteAllBytes(path, output.ToArray());
    }

    /// <summary>Data sebesar ini yang diawali dan diakhiri penanda JPEG (isinya tidak perlu gambar sungguhan).</summary>
    private static byte[] Jpeg(int size)
    {
        var data = new byte[size];
        data[0] = 0xFF;
        data[1] = 0xD8;
        data[2] = 0xFF;
        data[^2] = 0xFF;
        data[^1] = 0xD9;
        return data;
    }
}
