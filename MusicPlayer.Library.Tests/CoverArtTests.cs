using MusicPlayer.Library;
using TagLib;
using File = System.IO.File;

namespace MusicPlayer.Library.Tests;

public sealed class CoverArtTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("AppMus-CoverArt-");
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aK1sAAAAASUVORK5CYII=");

    public void Dispose() => _folder.Delete(recursive: true);

    private string Track(string extension = "flac")
    {
        string source = Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", $"silence.{extension}");
        string path = Path.Combine(_folder.FullName, $"track.{extension}");
        File.Copy(source, path);
        return path;
    }

    private static void WritePictures(string path, params TagPicture[] pictures) =>
        TagEditor.Write(path, new Dictionary<string, string>(), pictures);

    private static void CheckCover(string path, byte[]? expected)
    {
        using var stream = new MemoryStream();
        Assert.Equal(expected is not null, CoverArt.TryCopyTo(path, stream));
        Assert.Equal(expected ?? [], stream.ToArray());
        Assert.Equal(expected, CoverArt.TryRead(path));
    }

    [Fact]
    public void Flac_SelectsFirstFrontCoverWithoutCopyingAdjacentData()
    {
        string path = Track();
        byte[] chosen = new byte[600_003];
        new Random(12).NextBytes(chosen);
        Png.CopyTo(chosen, 0);
        WritePictures(path,
            new(PictureType.BackCover, "image/png", Png),
            new(PictureType.FrontCover, "image/png", chosen, "Sampul 日本語"),
            new(PictureType.FrontCover, "image/png", Png));
        File.WriteAllBytes(Path.Combine(_folder.FullName, "cover.jpg"), [1, 2, 3]);
        byte[] original = File.ReadAllBytes(path);

        CheckCover(path, chosen);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void Flac_WithoutFrontCoverUsesFirstPicture()
    {
        string path = Track();
        WritePictures(path,
            new(PictureType.BackCover, "image/png", Png),
            new(PictureType.Other, "image/png", [.. Png, 1]));

        CheckCover(path, Png);
    }

    [Fact]
    public void LeadingId3AndFlacPicturesKeepTagLibSelection()
    {
        string path = Track();
        WritePictures(path, new TagPicture(PictureType.BackCover, "image/png", [.. Png, 1]));
        var id3 = new TagLib.Id3v2.Tag
        {
            Pictures = [new Picture(new ByteVector(Png)) { Type = PictureType.FrontCover, MimeType = "image/png" }]
        };
        File.WriteAllBytes(path, [.. id3.Render().Data, .. File.ReadAllBytes(path)]);

        byte[] expected;
        using (var file = TagLib.File.Create(path))
        {
            var pictures = file.Tag.Pictures;
            expected = (pictures.FirstOrDefault(p => p.Type == PictureType.FrontCover) ?? pictures[0]).Data.Data;
        }
        CheckCover(path, expected);
    }

    [Fact]
    public void Flac_ArtworkChangesAreVisibleAndFileHandlesAreReleased()
    {
        string path = Track();
        string folderCover = Path.Combine(_folder.FullName, "cover.png");
        File.WriteAllBytes(folderCover, Png);
        WritePictures(path, new TagPicture(PictureType.FrontCover, "image/png", [.. Png, 1]));
        CheckCover(path, [.. Png, 1]);
        WritePictures(path, new TagPicture(PictureType.FrontCover, "image/png", [.. Png, 2]));
        CheckCover(path, [.. Png, 2]);
        WritePictures(path);
        CheckCover(path, Png);
        File.WriteAllBytes(folderCover, [.. Png, 3]);
        CheckCover(path, [.. Png, 3]);
        File.Delete(folderCover);
        CheckCover(path, null);
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("m4a")]
    public void OtherContainersUseEmbeddedPicture(string extension)
    {
        string path = Track(extension);
        WritePictures(path, new TagPicture(PictureType.FrontCover, "image/png", Png));
        CheckCover(path, Png);
    }

    [Fact]
    public void TruncatedMetadataStillAllowsFolderCover()
    {
        string path = Track();
        File.WriteAllBytes(path, "fLaC\0\0\0\x22"u8.ToArray());
        CheckCover(path, null);
        File.WriteAllBytes(Path.Combine(_folder.FullName, "folder.png"), Png);
        CheckCover(path, Png);
        File.WriteAllBytes(Path.Combine(_folder.FullName, "cover.png"), [.. Png, 1]);
        CheckCover(path, [.. Png, 1]);
    }

    [Fact]
    public void CopyFailureReleasesTheFlacForTheNextRead()
    {
        string path = Track();
        WritePictures(path, new TagPicture(PictureType.FrontCover, "image/png", Png));
        using var readOnly = new MemoryStream([], writable: false);

        Assert.Throws<NotSupportedException>(() => CoverArt.TryCopyTo(path, readOnly));
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        CheckCover(path, Png);
    }

    [Fact]
    public void CopyingLargeFlacPictureDoesNotAllocatePictureSizedArrays()
    {
        string path = Track();
        byte[] large = new byte[1_048_603];
        Png.CopyTo(large, 0);
        WritePictures(path, new TagPicture(PictureType.FrontCover, "image/png", large));
        CheckCover(path, large);
        Assert.True(CoverArt.TryCopyTo(path, Stream.Null));

        long start = GC.GetAllocatedBytesForCurrentThread();
        bool copied = CoverArt.TryCopyTo(path, Stream.Null);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.True(copied);
        Assert.True(allocated < large.Length / 2, $"Allocated {allocated} bytes for {large.Length} bytes of artwork.");
    }
}
