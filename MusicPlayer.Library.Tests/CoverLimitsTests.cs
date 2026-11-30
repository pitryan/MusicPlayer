namespace MusicPlayer.Library.Tests;

/// <summary>
/// Cover yang terlalu besar untuk diputar di Windows (CoverLimits): dikenali di FLAC, ditolak saat ditulis, dan bisa diganti
/// gambar yang lebih kecil tanpa mengubah gambar lain di file.
/// </summary>
public sealed class CoverLimitsTests : IDisposable
{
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
    public void FlacWithACoverOf4MiB_IsTooLargeToPlay_ButASmallerOneIsNot()
    {
        string large = Flac("large.flac", Jpeg(4 * 1024 * 1024 + 100));
        string small = Flac("small.flac", Jpeg(3 * 1024 * 1024));

        Assert.True(CoverLimits.TooLargeToPlay(large) >= CoverLimits.WindowsFlacPictureLimit);
        Assert.Null(CoverLimits.TooLargeToPlay(small));
        Assert.Null(CoverLimits.TooLargeToPlay(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.mp3")));
    }

    [Fact]
    public void LibraryHealth_ListsSongsThatCantPlay()
    {
        string large = Flac("large.flac", Jpeg(5 * 1024 * 1024));
        Flac("small.flac", Jpeg(1024));

        var report = LibraryHealth.Scan([_root]);

        var item = Assert.Single(report.LargeCovers);
        Assert.Equal(large, item.Path);
    }

    [Fact]
    public void WritingACoverThatWouldStopTheSongFromPlaying_IsRefused()
    {
        string path = Flac("song.flac", Jpeg(1024));
        byte[] before = File.ReadAllBytes(path);

        var ex = Assert.Throws<InvalidDataException>(() => TagEditor.Write(path, new Dictionary<string, string>(),
            [new TagPicture(TagLib.PictureType.FrontCover, "image/jpeg", Jpeg(4 * 1024 * 1024))]));

        Assert.Contains("4 MB", ex.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task OnlyOversizedPictures_AreReplaced_KeepingTheirTypeAndDescription()
    {
        byte[] small = Jpeg(2048), large = Jpeg(CoverLimits.TargetBytes + 1), shrunk = Jpeg(1000);
        var pictures = new List<TagPicture>
        {
            new(TagLib.PictureType.FrontCover, "image/png", large, "front"),
            new(TagLib.PictureType.BackCover, "image/jpeg", small, "back"),
        };

        var result = await CoverLimits.ShrinkOversizedAsync(pictures, _ => Task.FromResult<byte[]?>(shrunk));

        Assert.NotNull(result);
        Assert.Equal((TagLib.PictureType.FrontCover, "image/jpeg", "front"), (result[0].Type, result[0].MimeType, result[0].Description));
        Assert.Equal(shrunk, result[0].Data);
        Assert.Same(pictures[1], result[1]);
        Assert.Null(await CoverLimits.ShrinkOversizedAsync([pictures[1]], _ => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task CoverThatCantBeMadeSmallEnough_IsAnError()
    {
        var pictures = new List<TagPicture> { new(TagLib.PictureType.FrontCover, "image/jpeg", Jpeg(CoverLimits.TargetBytes + 1)) };

        await Assert.ThrowsAsync<InvalidDataException>(() => CoverLimits.ShrinkOversizedAsync(pictures, _ => Task.FromResult<byte[]?>(null)));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CoverLimits.ShrinkOversizedAsync(pictures, _ => Task.FromResult<byte[]?>(Jpeg(CoverLimits.TargetBytes + 1))));
    }

    [Fact]
    public async Task ShrunkCovers_MakeTheSongPlayable_AndKeepTheOtherPicturesAndTags()
    {
        string path = Flac("song.flac", Jpeg(5 * 1024 * 1024), back: Jpeg(4096));
        var pictures = TagEditor.Read(path).Pictures;

        var replaced = await CoverLimits.ShrinkOversizedAsync(pictures, _ => Task.FromResult<byte[]?>(Jpeg(200_000)));
        TagEditor.Write(path, new Dictionary<string, string>(), replaced);

        Assert.Null(CoverLimits.TooLargeToPlay(path));
        var after = TagEditor.Read(path);
        Assert.Equal([TagLib.PictureType.FrontCover, TagLib.PictureType.BackCover], after.Pictures.Select(p => p.Type));
        Assert.Equal(200_000, after.Pictures[0].Data.Length);
        Assert.Equal(4096, after.Pictures[1].Data.Length);
        Assert.Equal("Title", after.Get("title"));
    }

    /// <summary>FLAC hening dengan judul dan cover depan (dan belakang) sebesar ini, ditulis lewat TagLib langsung.</summary>
    private string Flac(string name, byte[] front, byte[]? back = null)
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
            pictures.Add(new TagLib.Picture(new TagLib.ByteVector(back)) { Type = TagLib.PictureType.BackCover, MimeType = "image/jpeg" });
        file.Tag.Pictures = pictures.ToArray();
        file.Save();
        return path;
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
