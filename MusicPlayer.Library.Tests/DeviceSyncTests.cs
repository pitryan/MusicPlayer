namespace MusicPlayer.Library.Tests;

/// <summary>Sync seluruh library dengan "perangkat" (folder sementara), lewat DeviceSync.</summary>
public sealed class DeviceSyncTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MusicPlayer.Library.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _library;
    private readonly string _device;

    public DeviceSyncTests()
    {
        _library = Path.Combine(_root, "music", "Japan");
        _device = Path.Combine(_root, "device");
        Directory.CreateDirectory(_library);
        Directory.CreateDirectory(_device);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task OldCopyInAnotherFolder_IsReplacedAtThePcPath_AndThePlaylistFollows()
    {
        var track = Song(Path.Combine(_library, "YOASOBI", "THE BOOK 2", "02 三原色.flac"), "三原色", "YOASOBI", "THE BOOK 2", 2);
        string old = Path.Combine(_device, "Japan", "YOASOBI", "THE BOOK 2 [FLAC]", "002-三原色.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.Copy(track.FilePath, old);
        Tag(old, "三原色", "YOASOBI", "THE BOOK 2", 2);
        File.WriteAllText(Path.Combine(_device, "Mix.m3u"), "#EXTM3U\r\nJapan/YOASOBI/THE BOOK 2 [FLAC]/002-三原色.flac\r\n");

        var state = Analyze(track);
        var song = Assert.Single(state.Songs);
        Assert.Equal(DeviceSongStatus.NeedsUpdate, song.Status);

        var result = await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        string target = Path.Combine(_device, "Japan", "YOASOBI", "THE BOOK 2", "02 三原色.flac");
        Assert.Equal(1, result.Copied);
        Assert.True(File.Exists(target));
        Assert.False(File.Exists(old));
        Assert.False(Directory.Exists(Path.GetDirectoryName(old))); // folder lama yang kosong ikut dihapus
        Assert.Contains("Japan/YOASOBI/THE BOOK 2/02 三原色.flac", File.ReadAllText(Path.Combine(_device, "Mix.m3u")));
        Assert.Equal(DeviceSongStatus.Synced, Assert.Single(Analyze(track).Songs).Status);
    }

    [Fact]
    public async Task NewSong_IsCopied_AndAfterwardsSynced()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);

        var state = Analyze(track);
        Assert.Equal(DeviceSongStatus.PcOnly, Assert.Single(state.Songs).Status);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);

        Assert.Equal(DeviceSongStatus.Synced, Assert.Single(Analyze(track).Songs).Status);
    }

    [Fact]
    public async Task NewLyricsForASyncedSong_AreSentWithoutCopyingTheSongAgain()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        var state = Analyze(track);
        await DeviceSync.SendAsync(state, state.Songs, null, null, CancellationToken.None);
        File.WriteAllText(Path.ChangeExtension(track.FilePath, ".lrc"), "[00:01.00]x");

        state = Analyze(track);
        Assert.Equal(DeviceSongStatus.Synced, Assert.Single(state.Songs).Status);
        Assert.Single(state.NewLyrics);
        var result = await DeviceSync.SendAsync(state, [], null, null, CancellationToken.None, includeNewLyrics: true);

        Assert.Equal(0, result.Copied);
        Assert.True(File.Exists(Path.Combine(_device, "Japan", "a.lrc")));
    }

    [Fact]
    public void SongsOnlyOnTheDevice_AreListed()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        string other = Path.Combine(_device, "Japan", "RADWIMPS", "x.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.Copy(track.FilePath, other);
        Tag(other, "前前前世", "RADWIMPS", "君の名は。", 3);

        var state = Analyze(track);

        Assert.Equal(Path.Combine("Japan", "RADWIMPS", "x.flac"), Assert.Single(state.DeviceOnly).RelativePath);
    }

    [Fact]
    public async Task DeviceOnlySongs_AreCopiedIntoTheMatchingLibraryFolder_OrTheChosenOne()
    {
        var track = Song(Path.Combine(_library, "a.flac"), "A", "B", "C", 1);
        string japan = Path.Combine(_device, "Japan", "RADWIMPS", "01 前前前世.flac");
        string niki = Path.Combine(_device, "NIKI", "BUZZ", "01 Afraid.flac");
        foreach (var (path, title) in new[] { (japan, "前前前世"), (niki, "Afraid") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(track.FilePath, path);
            Tag(path, title, "X", "Y", 1);
        }
        File.WriteAllText(Path.ChangeExtension(japan, ".lrc"), "[00:01.00]x");
        var state = Analyze(track);

        var withoutChoice = DeviceSync.PlanImport(state.DeviceOnly, _device, [_library], null);
        Assert.Single(withoutChoice.Items);
        Assert.Equal(Path.Combine("NIKI", "BUZZ", "01 Afraid.flac"), Assert.Single(withoutChoice.Unmapped).RelativePath);

        string english = Path.Combine(_root, "music", "English");
        var plan = DeviceSync.PlanImport(state.DeviceOnly, _device, [_library], english);
        Assert.Equal(2, await DeviceSync.ImportAsync(state, plan, null, CancellationToken.None));

        Assert.True(File.Exists(Path.Combine(_library, "RADWIMPS", "01 前前前世.flac")));
        Assert.True(File.Exists(Path.Combine(_library, "RADWIMPS", "01 前前前世.lrc")));
        Assert.True(File.Exists(Path.Combine(english, "NIKI", "BUZZ", "01 Afraid.flac")));
        Assert.True(File.Exists(japan)); // perangkat tidak diubah

        // Sesudahnya lagu-lagu itu dikenali sebagai pasangan library-nya
        string imported = Path.Combine(_library, "RADWIMPS", "01 前前前世.flac");
        var importedTrack = TagReader.Read(imported, FileStamp.From(new FileInfo(imported)), out _);
        Assert.Equal(DeviceSongStatus.Synced, Analyze(importedTrack).Songs.Single().Status);
    }

    [Fact]
    public void ImportNeverOverwritesALibraryFile()
    {
        // Nama file sama, lagu lain (durasinya jauh berbeda): bukan pasangan, dan tidak boleh menimpa lagu library
        string path = Path.Combine(_library, "RADWIMPS", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Wav(10));
        var track = TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
        string there = Path.Combine(_device, "Japan", "RADWIMPS", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(there)!);
        File.WriteAllBytes(there, Wav(60));

        var state = Analyze(track);
        var plan = DeviceSync.PlanImport(state.DeviceOnly, _device, [_library], null);

        Assert.Empty(plan.Items);
        Assert.Single(plan.Conflicts);
    }

    private DeviceSyncState Analyze(params Track[] tracks)
    {
        var manifest = DeviceManifest.Load(_device);
        DeviceCopy.RefreshIndex(_device, manifest);
        return DeviceSync.Analyze(tracks, [_library], _device, manifest);
    }

    private static Track Song(string path, string title, string artist, string album, int number)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.flac"), path);
        Tag(path, title, artist, album, number);
        return TagReader.Read(path, FileStamp.From(new FileInfo(path)), out _);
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
        BitConverter.TryWriteBytes(bytes.AsSpan(20), (short)1);
        BitConverter.TryWriteBytes(bytes.AsSpan(22), (short)1);
        BitConverter.TryWriteBytes(bytes.AsSpan(24), 8000);
        BitConverter.TryWriteBytes(bytes.AsSpan(28), 8000);
        BitConverter.TryWriteBytes(bytes.AsSpan(32), (short)1);
        BitConverter.TryWriteBytes(bytes.AsSpan(34), (short)8);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BitConverter.TryWriteBytes(bytes.AsSpan(40), data);
        bytes.AsSpan(44).Fill(0x80);
        return bytes;
    }

    private static void Tag(string path, string title, string artist, string album, int number)
    {
        using var file = TagLib.File.Create(path);
        file.Tag.Title = title;
        file.Tag.Performers = [artist];
        file.Tag.Album = album;
        file.Tag.Track = (uint)number;
        file.Save();
    }
}
