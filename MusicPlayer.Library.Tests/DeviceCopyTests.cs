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

    [Fact]
    public void LeftoverHalfCopiedFile_IsRemoved_AndNotTakenForTheSong()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        string leftover = Path.Combine(_device, "Japan", "a.copying.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        File.Copy(track.FilePath, leftover);

        var plan = DeviceCopy.Plan([track], [_library], _device, Scan());

        Assert.False(File.Exists(leftover));
        Assert.Equal(1, plan.SongsToCopy);
    }

    [Fact]
    public async Task CopyReplacedOnTheDevice_IsNoLongerTreatedAsOurs()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        var manifest = Scan();
        await DeviceCopy.CopyAsync(DeviceCopy.Plan([track], [_library], _device, manifest), manifest, null, null, CancellationToken.None);
        manifest.Save(_device);
        Assert.NotEmpty(DeviceManifest.Load(_device).Copies);

        File.WriteAllBytes(Path.Combine(_device, "Japan", "a.flac"), Wav(30));

        Assert.Empty(Scan().Copies);
    }

    [Fact]
    public void AnotherFileAtTheDestination_IsNeverOverwritten()
    {
        string path = Path.Combine(_library, "a.wav");
        File.WriteAllBytes(path, Wav(10));
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        string other = Path.Combine(_device, "Japan", "a.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(other, Wav(60)); // nama sama, lagu lain

        var plan = DeviceCopy.Plan([track], [_library], _device, Scan());

        Assert.Equal(0, plan.SongsToCopy);
        Assert.Equal([other], plan.Conflicts);
    }

    [Fact]
    public void TwoLibraryFoldersWithTheSameName_DoNotShareOneCopy()
    {
        string second = Path.Combine(_root, "other", "Japan");
        string firstPath = Path.Combine(_library, "x", "01.wav");
        string secondPath = Path.Combine(second, "x", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(firstPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(secondPath)!);
        File.WriteAllBytes(firstPath, Wav(10));
        File.WriteAllBytes(secondPath, Wav(20));
        var first = TagReader.Read(firstPath, FileStamp.From(new FileInfo(firstPath)), out _);
        var other = TagReader.Read(secondPath, FileStamp.From(new FileInfo(secondPath)), out _);

        var plan = DeviceCopy.Plan([first, other], [_library, second], _device, Scan());

        Assert.Equal(1, plan.SongsToCopy);
        Assert.Single(plan.Conflicts);
    }

    [Fact]
    public void DeviceInsideTheLibrary_IsRefused()
    {
        Assert.True(DeviceCopy.IsInsideLibrary(Path.Combine(_library, "sub"), [_library]));
        Assert.True(DeviceCopy.IsInsideLibrary(_library, [_library]));
        Assert.False(DeviceCopy.IsInsideLibrary(_device, [_library]));
    }

    [Fact]
    public void IdenticalSongAlreadyAtItsPlace_IsAdopted_SoLaterChangesAreSent()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        string there = Path.Combine(_device, "Japan", "a.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(there)!);
        File.Copy(track.FilePath, there);
        File.SetLastWriteTimeUtc(there, File.GetLastWriteTimeUtc(track.FilePath));

        var manifest = Scan();
        Assert.Equal(1, DeviceCopy.Plan([track], [_library], _device, manifest).SongsOnDevice);
        Assert.True(manifest.Copies.ContainsKey(Path.Combine("Japan", "a.flac")));
        manifest.Save(_device);

        // Cover baru di PC: judul, artis, dan durasinya sama, tapi file-nya berubah
        using (var file = TagLib.File.Create(track.FilePath))
        {
            file.Tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(Jpeg(400, 400, false))) { Type = TagLib.PictureType.FrontCover }];
            file.Save();
        }
        File.SetLastWriteTimeUtc(track.FilePath, DateTime.UtcNow.AddMinutes(5));

        Assert.Equal(1, DeviceCopy.Plan([track], [_library], _device, Scan()).SongsChanged);
    }

    [Fact]
    public void GenericTitleOnAnotherAlbum_IsNotTheSameSong()
    {
        string path = Path.Combine(_library, "Album 2", "01 Intro.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Wav(30));
        Tag(path, "Intro", "Artist", "Album 2");
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        string other = Path.Combine(_device, "Artist", "Album 1", "1-01 Intro.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(other, Wav(31));
        Tag(other, "Intro", "Artist", "Album 1");

        Assert.Equal(1, DeviceCopy.Plan([track], [_library], _device, Scan()).SongsToCopy);
    }

    [Fact]
    public void NewLyricsForASongAlreadyOnTheDevice_AreSent()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        string there = Path.Combine(_device, "Japan", "a.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(there)!);
        File.Copy(track.FilePath, there);
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".lrc"), "[00:01.00]x");

        var plan = DeviceCopy.Plan([track], [_library], _device, Scan());

        Assert.Equal(0, plan.SongsToCopy);
        Assert.Equal(Path.ChangeExtension(there, ".lrc"), Assert.Single(plan.ToCopy).Destination);
    }

    [Fact]
    public async Task Mp3Copy_WithANewCover_IsWrittenAsId3v23()
    {
        string path = Path.Combine(_library, "a.mp3");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.mp3"), path);
        using (var file = TagLib.File.Create(path))
        {
            file.Tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(Jpeg(1400, 1400, true))) { Type = TagLib.PictureType.FrontCover }];
            file.Save();
        }
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);

        var manifest = Scan();
        await DeviceCopy.CopyAsync(DeviceCopy.Plan([track], [_library], _device, manifest), manifest,
            _ => Task.FromResult<byte[]?>(Jpeg(500, 500, false)), null, CancellationToken.None);

        string copyPath = Path.Combine(_device, "Japan", "a.mp3");
        using (var copy = TagLib.File.Create(copyPath))
            Assert.Equal(Jpeg(500, 500, false), copy.Tag.Pictures.Single().Data.Data);

        // Dari header file-nya: properti Version milik TagLib mengikuti pengaturan global kalau ForceDefaultVersion aktif
        byte[] header = File.ReadAllBytes(copyPath)[..4];
        Assert.Equal("ID3"u8.ToArray(), header[..3]);
        Assert.Equal(3, header[3]);
    }

    [Fact]
    public void GenericFileNameOnAnotherAlbum_IsNotTheSameSong()
    {
        string path = Path.Combine(_library, "Album B", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Wav(30));
        Tag(path, "Song B", "Artist B", "Album B");
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        string other = Path.Combine(_device, "Japan", "Album A", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(other, Wav(30));
        Tag(other, "Song A", "Artist A", "Album A");

        Assert.Equal(1, DeviceCopy.Plan([track], [_library], _device, Scan()).SongsToCopy);
    }

    [Fact]
    public void LibraryFolderOnTheDevice_IsNeverWritten()
    {
        // Folder library kedua berada di perangkat: lagunya yang identik tidak boleh dicatat sebagai salinan, lalu ditimpa
        string onDevice = Path.Combine(_device, "Japan");
        var pc = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        string there = Path.Combine(onDevice, "a.flac");
        Directory.CreateDirectory(onDevice);
        File.Copy(pc.FilePath, there);
        File.SetLastWriteTimeUtc(there, File.GetLastWriteTimeUtc(pc.FilePath));
        File.WriteAllText(Path.ChangeExtension(pc.FilePath, ".lrc"), "[00:01.00]x");

        var manifest = Scan();
        var plan = DeviceCopy.Plan([pc], [_library, onDevice], _device, manifest);

        Assert.Empty(manifest.Copies);
        Assert.Empty(plan.ToCopy);
    }

    [Fact]
    public void LyricsSharedByTwoSongs_AreCopiedOnce()
    {
        var flac = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        string mp3Path = Path.Combine(_library, "a.mp3");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.mp3"), mp3Path);
        var mp3 = TagReader.Read(mp3Path, FileStamp.From(new FileInfo(mp3Path)), out _);
        File.WriteAllText(Path.Combine(_library, "a.lrc"), "[00:01.00]x");

        var plan = DeviceCopy.Plan([flac, mp3], [_library], _device, Scan());

        Assert.Single(plan.ToCopy, i => !i.IsSong);
    }

    [Fact]
    public void OnlyTemporaryMusicFiles_AreCleanedUp()
    {
        string document = Path.Combine(_device, "Docs", "report.copying.docx");
        Directory.CreateDirectory(Path.GetDirectoryName(document)!);
        File.WriteAllText(document, "x");

        Scan();

        Assert.True(File.Exists(document));
    }

    [Fact]
    public async Task TimeShiftOnTheDevice_KeepsTheCopyAsOurs()
    {
        // FAT32 menyimpan waktu lokal: setelah pergantian zona waktu, waktu ubah semua file bergeser satu jam
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C");
        var manifest = Scan();
        await DeviceCopy.CopyAsync(DeviceCopy.Plan([track], [_library], _device, manifest), manifest, null, null, CancellationToken.None);
        manifest.Save(_device);

        string copy = Path.Combine(_device, "Japan", "a.flac");
        File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(copy).AddHours(1));

        Assert.NotEmpty(Scan().Copies);
    }

    [Fact]
    public void AnotherVocalVersions_AreNotTakenForTheSameSong()
    {
        // Album "another vocal": judul, album, dan durasi sama, hanya penyanyi dan nomor track-nya yang berbeda
        const string album = "アナザーボーカルアルバム";
        Track Library(int number, string singer)
        {
            string path = Path.Combine(_library, album, $"{number:00} 悔やむと書いてミライ.wav");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Wav(30));
            Tag(path, "悔やむと書いてミライ", singer, album);
            using (var file = TagLib.File.Create(path)) { file.Tag.Track = (uint)number; file.Save(); }
            return TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        }
        var kanade = Library(1, "宵崎奏");
        var mafuyu = Library(10, "朝比奈まふゆ");
        var ena = Library(18, "東雲絵名");

        string onDevice = Path.Combine(_device, "Japan", album + " [FLAC]", "01.悔やむと書いてミライ.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(onDevice)!);
        File.Copy(kanade.FilePath, onDevice);
        using (var file = TagLib.File.Create(onDevice)) { file.Tag.Track = 1; file.Save(); }

        var plan = DeviceCopy.Plan([kanade, mafuyu, ena], [_library], _device, Scan());

        Assert.Equal(onDevice, plan.Playlist.Single(p => p.Track == kanade).DevicePath);
        Assert.Equal(2, plan.SongsToCopy);
    }

    [Fact]
    public void FeaturingInTheTitle_IsIgnored()
    {
        // Echo Mini: "ツバメ ( feat. ミドリーズ )" oleh YOASOBI; PC: "ツバメ" oleh "YOASOBI with ミドリーズ"
        string path = Path.Combine(_library, "THE BOOK 2", "01 ツバメ.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Wav(30));
        Tag(path, "ツバメ", "YOASOBI with ミドリーズ", "THE BOOK 2");
        using (var file = TagLib.File.Create(path)) { file.Tag.Track = 1; file.Save(); }
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        string old = Path.Combine(_device, "Japan", "YOASOBI", "THE BOOK 2", "001-ツバメ ( feat. ミドリーズ ).wav");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.WriteAllBytes(old, Wav(30));
        Tag(old, "ツバメ ( feat. ミドリーズ )", "YOASOBI", "THE BOOK 2");
        using (var file = TagLib.File.Create(old)) { file.Tag.Track = 1; file.Save(); }

        Assert.Equal(old, DeviceCopy.Plan([track], [_library], _device, Scan()).Playlist.Single().DevicePath);
    }

    [Fact]
    public void SameTrackOfTheSameAlbum_AllowsASlightlyDifferentLength()
    {
        string path = Path.Combine(_library, "THE BOOK 2", "03 大正浪漫.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Wav(166));
        Tag(path, "大正浪漫", "YOASOBI", "THE BOOK 2");
        using (var file = TagLib.File.Create(path)) { file.Tag.Track = 3; file.Save(); }
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        string old = Path.Combine(_device, "Japan", "YOASOBI", "THE BOOK 2", "003-大正浪漫.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.WriteAllBytes(old, Wav(169));
        Tag(old, "大正浪漫", "YOASOBI", "THE BOOK 2");
        using (var file = TagLib.File.Create(old)) { file.Tag.Track = 3; file.Save(); }

        Assert.Equal(old, DeviceCopy.Plan([track], [_library], _device, Scan()).Playlist.Single().DevicePath);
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
    public async Task Sync_ReportsVerifiedCovers_AndDoesNotTouchTheOriginalOrAudio()
    {
        var track = SongWithCover("big", Jpeg(1200, 900, true));
        var small = SongWithCover("small", Jpeg(400, 300, false));
        var plain = Song(Path.Combine(_library, "plain.flac"), "Plain", "B", "C");
        var original = File.ReadAllBytes(track.FilePath);
        var state = DeviceSync.Analyze([track, small, plain], [_library], _device, Scan());
        int calls = 0;
        var result = await DeviceSync.SendAsync(state, state.Songs, _ =>
        {
            calls++;
            return Task.FromResult<byte[]?>(Jpeg(500, 375, false));
        }, null, default);
        Assert.Equal(3, result.Copied);
        Assert.Equal((1, 1, 1), (calls, result.Covers.Resized, result.Covers.Compatible));
        Assert.Empty(result.Covers.ToReview);
        Assert.Equal(original, File.ReadAllBytes(track.FilePath));
        using var copy = TagLib.File.Create(state.Songs[0].Target);
        Assert.Equal(Jpeg(500, 375, false), Assert.Single(copy.Tag.Pictures).Data.Data);
        Assert.Equal(FlacAudio(original), FlacAudio(File.ReadAllBytes(state.Songs[0].Target)));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("exception")]
    [InlineData("progressive")]
    [InlineData("large")]
    [InlineData("invalid")]
    public async Task FailedResize_ReportsOriginalAndKeepsExactCopy(string failure)
    {
        var track = SongWithCover("big", Jpeg(1400, 1400, true));
        var state = DeviceSync.Analyze([track], [_library], _device, Scan());
        var result = await DeviceSync.SendAsync(state, state.Songs, _ => Task.FromResult<byte[]?>(failure switch
        {
            "null" => null,
            "exception" => throw new InvalidDataException(),
            "progressive" => Jpeg(500, 500, true),
            "large" => Jpeg(501, 500, false),
            _ => [0xff, 0xd8, 0xff, 0xd9],
        }), null, default);
        Assert.Equal(1, result.Copied);
        Assert.Equal(0, result.Covers.Resized);
        var path = Assert.Single(result.Covers.ToReview);
        Assert.Equal(File.ReadAllBytes(track.FilePath), File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Recheck_OnlyChangesManagedCovers_AndSecondPassDoesNoWork()
    {
        var track = SongWithCover("big", Jpeg(1200, 900, false));
        var original = File.ReadAllBytes(track.FilePath);
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".lrc"), "words");
        var state = DeviceSync.Analyze([track], [_library], _device, Scan());
        await DeviceSync.SendAsync(state, state.Songs, null, null, default);
        string copy = Assert.Single(state.Songs).Target;
        string foreign = Path.Combine(_device, "other.flac");
        File.Copy(copy, foreign);
        int calls = 0;
        Task<byte[]?> Resize(byte[] data)
        {
            calls++;
            return Task.FromResult<byte[]?>(Jpeg(500, 375, false));
        }
        for (int pass = 0; pass < 2; pass++)
        {
            var current = DeviceSync.Analyze([track], [_library], _device, Scan());
            Assert.Equal(DeviceSongStatus.Synced, Assert.Single(current.Songs).Status);
            var report = await DeviceSync.RecheckCoversAsync(current, Resize, null, default);
            Assert.Equal((1 - pass, pass), (report.Resized, report.Compatible));
            Assert.Empty(report.ToReview);
        }
        Assert.Equal(1, calls);
        Assert.Equal(original, File.ReadAllBytes(foreign));
        Assert.Equal(original, File.ReadAllBytes(track.FilePath));
        Assert.Equal("words", File.ReadAllText(Path.ChangeExtension(copy, ".lrc")));
        Assert.Equal(FlacAudio(original), FlacAudio(File.ReadAllBytes(copy)));
        using var installed = TagLib.File.Create(copy);
        Assert.Equal(Jpeg(500, 375, false), Assert.Single(installed.Tag.Pictures).Data.Data);
    }

    [Fact]
    public async Task CancellingCoverRecheck_PreservesTheOriginalAndCleansUp()
    {
        var track = SongWithCover("cancel", Jpeg(900, 900, false));
        var state = DeviceSync.Analyze([track], [_library], _device, Scan());
        await DeviceSync.SendAsync(state, state.Songs, null, null, default);
        var current = DeviceSync.Analyze([track], [_library], _device, Scan());
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DeviceSync.RecheckCoversAsync(current, _ =>
            {
                cts.Cancel();
                return Task.FromResult<byte[]?>(Jpeg(500, 500, false));
            }, null, cts.Token));
        Assert.Equal(File.ReadAllBytes(track.FilePath), File.ReadAllBytes(current.Songs[0].Target));
        Assert.Empty(Directory.EnumerateFiles(_device, "*.copying.*", SearchOption.AllDirectories));
    }

    private Track SongWithCover(string name, byte[] image)
    {
        var track = Song(Path.Combine(_library, name + ".flac"), name, "B", "C");
        using (var file = TagLib.File.Create(track.FilePath))
        {
            file.Tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(image)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/jpeg" }];
            file.Save();
        }
        return TagReader.Read(track.FilePath, FileStamp.From(new FileInfo(track.FilePath)), out _);
    }

    private static byte[] FlacAudio(byte[] data)
    {
        Assert.True(data.AsSpan().StartsWith("fLaC"u8));
        int offset = 4;
        while (true)
        {
            bool last = (data[offset] & 0x80) != 0;
            offset += 4 + (data[offset + 1] << 16) + (data[offset + 2] << 8) + data[offset + 3];
            if (last)
            {
                Assert.True(offset < data.Length);
                return data[offset..];
            }
        }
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

    /// <summary>WAV mono 8 kHz 8-bit berisi hening sepanjang <paramref name="seconds"/> detik.</summary>
    private static byte[] Wav(int seconds)
    {
        int data = 8000 * seconds;
        var bytes = new byte[44 + data];
        "RIFF"u8.CopyTo(bytes.AsSpan(0));
        BitConverter.TryWriteBytes(bytes.AsSpan(4), 36 + data);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BitConverter.TryWriteBytes(bytes.AsSpan(16), 16);
        BitConverter.TryWriteBytes(bytes.AsSpan(20), (short)1); // PCM
        BitConverter.TryWriteBytes(bytes.AsSpan(22), (short)1); // mono
        BitConverter.TryWriteBytes(bytes.AsSpan(24), 8000);
        BitConverter.TryWriteBytes(bytes.AsSpan(28), 8000);
        BitConverter.TryWriteBytes(bytes.AsSpan(32), (short)1);
        BitConverter.TryWriteBytes(bytes.AsSpan(34), (short)8);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BitConverter.TryWriteBytes(bytes.AsSpan(40), data);
        bytes.AsSpan(44).Fill(0x80);
        return bytes;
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
