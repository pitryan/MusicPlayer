namespace MusicPlayer.Library.Tests;

/// <summary>
/// Sync ke perangkat: "perangkat" adalah folder sementara, dan lagunya salinan file FLAC/MP3 dari TestData/Tags dengan tag yang
/// diatur tes ini.
/// </summary>
public sealed class DeviceCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MusicPlayer.Library.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _library;
    private readonly string _device;

    public DeviceCopyTests()
    {
        _library = Path.Combine(_root, "music", "Japan");
        _device = Path.Combine(_root, "device");
        Directory.CreateDirectory(_library);
        Directory.CreateDirectory(_device);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Destination_KeepsTheLibraryFolderName_AndTheFoldersInside()
    {
        string song = Path.Combine(@"D:\music\Japan", "Yorushika", "a.flac");

        Assert.Equal(@"E:\Japan\Yorushika\a.flac", DeviceCopy.DestinationFor(song, [@"D:\music\Japan"], @"E:\"));
        Assert.Equal(@"E:\Yorushika\a.flac", DeviceCopy.DestinationFor(@"D:\Yorushika\a.flac", [@"D:\"], @"E:\"));
        Assert.Equal(@"E:\Yorushika\a.flac", DeviceCopy.DestinationFor(song, [], @"E:\")); // di luar library
        Assert.Equal(@"E:\Japan\x\a.flac",
            DeviceCopy.DestinationFor(@"D:\music\Japan\x\a.flac", [@"D:\music", @"D:\music\Japan"], @"E:\"));
    }

    [Fact]
    public async Task NewSong_IsCopied_WithLyrics_ThenFoundOnTheDeviceNextTime()
    {
        var track = Song(Path.Combine(_library, "Artist", "01 a.flac"), "春泥棒", "ヨルシカ", "創作");
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".lrc"), "[00:01.00]x");

        var manifest = Scan();
        var plan = DeviceCopy.Plan([track, track], [_library], _device, manifest);
        Assert.Equal(1, plan.SongsToCopy);
        Assert.Equal(2, plan.ToCopy.Count);

        await DeviceCopy.CopyAsync(plan, manifest, null, null, CancellationToken.None);
        manifest.Save(_device);

        string copy = Path.Combine(_device, "Japan", "Artist", "01 a.flac");
        Assert.Equal(File.ReadAllBytes(track.FilePath), File.ReadAllBytes(copy));
        Assert.True(File.Exists(Path.ChangeExtension(copy, ".lrc")));
        Assert.Empty(Directory.EnumerateFiles(_device, "*.copying.*", SearchOption.AllDirectories));
        Assert.True(File.GetAttributes(Path.Combine(_device, DeviceManifest.FileName)).HasFlag(FileAttributes.Hidden));

        var again = DeviceCopy.Plan([track], [_library], _device, Scan());
        Assert.Equal(0, again.SongsToCopy);
        Assert.Equal(1, again.SongsOnDevice);
        Assert.Equal(copy, again.Playlist[0].DevicePath);
    }

    [Fact]
    public void SongCopiedEarlierIntoAnotherFolder_IsRecognisedByItsTags()
    {
        var track = Song(Path.Combine(_library, "25時、ナイトコードで。", "01 自傷無色.flac"), "自傷無色", "25時、ナイトコードで。", "SEKAI ALBUM vol.1");
        string elsewhere = Path.Combine(_device, "Japan", "25時、ナイトコードで", "[FLAC]", "01.自傷無色.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
        File.Copy(track.FilePath, elsewhere);

        var plan = DeviceCopy.Plan([track], [_library], _device, Scan());

        Assert.Equal(0, plan.SongsToCopy);
        Assert.Equal(elsewhere, plan.Playlist[0].DevicePath);
    }

    [Fact]
    public void DeviceFolderNamedLikeTheLibraryFolder_IsNotNestedAgain()
    {
        Assert.Equal(@"H:\Vocaloid\Giga\a.flac",
            DeviceCopy.DestinationFor(@"D:\music\Vocaloid\Giga\a.flac", [@"D:\music\Vocaloid"], @"H:\Vocaloid"));
    }

    [Fact]
    public void SongWhoseTagsWereEditedOnThePc_IsRecognisedByItsFileName()
    {
        // Di Echo Mini masih dengan tag lama: "劣等上等 feat. 鏡音リン・レン" oleh "Giga feat. 鏡音リン & 鏡音レン"
        var track = Song(Path.Combine(_library, "Giga", "01 劣等上等 feat. 鏡音リン・レン.flac"), "劣等上等", "Giga feat. 鏡音リン・レン", "劣等上等");
        string old = Path.Combine(_device, "Vocaloid", "Giga", "01 劣等上等 feat. 鏡音リン・レン.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.Copy(track.FilePath, old);
        Tag(old, "劣等上等 feat. 鏡音リン・レン", "Giga feat. 鏡音リン & 鏡音レン", "劣等上等 feat. 鏡音リン・レン");

        var plan = DeviceCopy.Plan([track], [_library], _device, Scan());

        Assert.Equal(0, plan.SongsToCopy);
        Assert.Equal(old, plan.Playlist[0].DevicePath);
    }

    [Fact]
    public void UntaggedSong_IsRecognisedByItsFileName()
    {
        string path = Path.Combine(_library, "DNA_Inst.flac");
        Directory.CreateDirectory(_library);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.flac"), path, overwrite: true);
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        string there = Path.Combine(_device, "Azari", "DNA", "DNA_Inst.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(there)!);
        File.Copy(path, there);

        Assert.Equal(0, DeviceCopy.Plan([track], [_library], _device, Scan()).SongsToCopy);
    }

    [Fact]
    public void SameTitleByAnotherArtist_IsNotTheSameSong()
    {
        var original = Song(Path.Combine(_library, "a.flac"), "少女レイ", "25時", "SEKAI");
        string cover = Path.Combine(_device, "Vocaloid", "01 Shojo Rei.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(cover)!);
        File.Copy(original.FilePath, cover);
        Tag(cover, "少女レイ", "mikitoP", "少女レイ");

        Assert.Equal(1, DeviceCopy.Plan([original], [_library], _device, Scan()).SongsToCopy);
    }

    [Fact]
    public async Task ChangedSongInTheLibrary_IsCopiedAgain_OverItsOldCopy()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        var manifest = Scan();
        await DeviceCopy.CopyAsync(DeviceCopy.Plan([track], [_library], _device, manifest), manifest, null, null, CancellationToken.None);
        manifest.Save(_device);

        Tag(track.FilePath, "A", "B", "C (Deluxe)");
        File.SetLastWriteTimeUtc(track.FilePath, DateTime.UtcNow.AddMinutes(5));
        var plan = DeviceCopy.Plan([track], [_library], _device, Scan());

        Assert.Equal(1, plan.SongsChanged);
        Assert.Equal(Path.Combine(_device, "Japan", "a.flac"), plan.ToCopy[0].Destination);
    }

    [Fact]
    public void LibraryFolderOnTheDevice_IsNotCopiedOntoItself()
    {
        string onDevice = Path.Combine(_device, "Vocaloid");
        var track = Song(Path.Combine(onDevice, "a.flac"), "A", "B", "C");

        var plan = DeviceCopy.Plan([track], [onDevice], _device, Scan());

        Assert.Equal(0, plan.SongsToCopy);
        Assert.Equal(1, plan.SongsOnDevice);
    }

    [Fact]
    public async Task Cancelled_LeavesNoHalfCopiedFile()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        var manifest = Scan();
        var plan = DeviceCopy.Plan([track], [_library], _device, manifest);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DeviceCopy.CopyAsync(plan, manifest, null, null, cancel.Token));

        Assert.Empty(Directory.EnumerateFiles(_device, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task BigCover_IsReplacedOnlyInTheCopy()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        byte[] big = Jpeg(1400, 1400, progressive: true);
        using (var file = TagLib.File.Create(track.FilePath))
        {
            file.Tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(big)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/jpeg" }];
            file.Save();
        }
        byte[] small = Jpeg(500, 500, progressive: false);

        var manifest = Scan();
        await DeviceCopy.CopyAsync(DeviceCopy.Plan([track], [_library], _device, manifest), manifest,
            _ => Task.FromResult<byte[]?>(small), null, CancellationToken.None);
        manifest.Save(_device);

        using (var copy = TagLib.File.Create(Path.Combine(_device, "Japan", "a.flac")))
            Assert.Equal(small, copy.Tag.Pictures.Single().Data.Data);
        using (var original = TagLib.File.Create(track.FilePath))
            Assert.Equal(big, original.Tag.Pictures.Single().Data.Data);

        // Ukurannya kini berbeda dari aslinya, tapi tetap dikenali sebagai salinan yang sama
        Assert.Equal(0, DeviceCopy.Plan([track], [_library], _device, Scan()).SongsToCopy);
    }

    [Theory]
    [InlineData(500, 500, false, false)]
    [InlineData(500, 445, false, false)]
    [InlineData(501, 300, false, true)]
    [InlineData(400, 400, true, true)]
    public void NeedsShrink_FollowsWhatTheEchoMiniShows(int width, int height, bool progressive, bool expected)
    {
        Assert.Equal(expected, DeviceCover.NeedsShrink(Jpeg(width, height, progressive)));
    }

    [Fact]
    public void FitSize_KeepsTheShape()
    {
        Assert.Equal((500, 500), DeviceCover.FitSize(1400, 1400));
        Assert.Equal((500, 375), DeviceCover.FitSize(1600, 1200));
        Assert.Equal((300, 200), DeviceCover.FitSize(300, 200));
    }

    private DeviceManifest Scan()
    {
        var manifest = DeviceManifest.Load(_device);
        DeviceCopy.RefreshIndex(_device, manifest);
        return manifest;
    }

    private static Track Song(string path, string title, string artist, string album)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.flac"), path);
        Tag(path, title, artist, album);
        return TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
    }

    private static void Tag(string path, string title, string artist, string album)
    {
        using var file = TagLib.File.Create(path);
        file.Tag.Title = title;
        file.Tag.Performers = [artist];
        file.Tag.Album = album;
        file.Save();
    }

    /// <summary>Header JPEG minimal: SOI, lalu SOF0 (baseline) atau SOF2 (progressive) dengan ukurannya, lalu EOI.</summary>
    private static byte[] Jpeg(int width, int height, bool progressive) =>
    [
        0xFF, 0xD8,
        0xFF, progressive ? (byte)0xC2 : (byte)0xC0, 0x00, 0x11, 0x08,
        (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width,
        0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01,
        0xFF, 0xD9,
    ];
}
