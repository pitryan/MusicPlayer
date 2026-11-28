namespace MusicPlayer.Library.Tests;

/// <summary>Send to Device: lagu disalin ke "perangkat" (folder sementara) dengan struktur folder library.</summary>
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
    }

    [Fact]
    public void Destination_UsesTheInnermostLibraryFolder()
    {
        Assert.Equal(@"E:\Japan\x\a.flac",
            DeviceCopy.DestinationFor(@"D:\music\Japan\x\a.flac", [@"D:\music", @"D:\music\Japan"], @"E:\"));
    }

    [Fact]
    public async Task Copy_CopiesSongsAndLyrics_ThenSkipsThemNextTime()
    {
        string song = Write(Path.Combine(_library, "Artist", "01 a.flac"), 3_000_000);
        Write(Path.ChangeExtension(song, ".lrc"), 100);

        var plan = DeviceCopy.Plan([song, song], [_library], _device);
        Assert.Equal(1, plan.Songs);
        Assert.Equal(2, plan.FilesToCopy);

        var reports = new List<DeviceCopyProgress>();
        await DeviceCopy.CopyAsync(plan, new SyncProgress(reports.Add), CancellationToken.None);

        string copy = Path.Combine(_device, "Japan", "Artist", "01 a.flac");
        Assert.Equal(File.ReadAllBytes(song), File.ReadAllBytes(copy));
        Assert.True(File.Exists(Path.ChangeExtension(copy, ".lrc")));
        Assert.Empty(Directory.EnumerateFiles(_device, "*.copying", SearchOption.AllDirectories));
        Assert.Equal(plan.BytesToCopy, reports[^1].BytesDone);

        var again = DeviceCopy.Plan([song], [_library], _device);
        Assert.Equal(0, again.FilesToCopy);
        Assert.Equal(1, again.SongsAlreadyThere);
    }

    [Fact]
    public void ChangedSong_IsCopiedAgain()
    {
        string song = Write(Path.Combine(_library, "a.flac"), 1000);
        string copy = Write(Path.Combine(_device, "Japan", "a.flac"), 999);

        Assert.True(DeviceCopy.Plan([song], [_library], _device).Items[0].NeedsCopy);

        File.WriteAllBytes(copy, File.ReadAllBytes(song));
        File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(song));
        Assert.False(DeviceCopy.Plan([song], [_library], _device).Items[0].NeedsCopy);
    }

    [Fact]
    public void LibraryFolderOnTheDevice_IsNotCopiedOntoItself()
    {
        string onDevice = Path.Combine(_device, "Vocaloid");
        string song = Write(Path.Combine(onDevice, "a.flac"), 1000);

        var plan = DeviceCopy.Plan([song], [onDevice], _device);

        Assert.Equal(0, plan.FilesToCopy);
        Assert.Equal(1, plan.SongsAlreadyThere);
    }

    [Fact]
    public async Task Cancelled_LeavesNoHalfCopiedFile()
    {
        string song = Write(Path.Combine(_library, "a.flac"), 5_000_000);
        var plan = DeviceCopy.Plan([song], [_library], _device);
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DeviceCopy.CopyAsync(plan,
            new SyncProgress(p => { if (p.BytesDone > 0) cancel.Cancel(); }), cancel.Token));

        Assert.Empty(Directory.EnumerateFiles(_device, "*", SearchOption.AllDirectories));
    }

    private static string Write(string path, int size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[size];
        new Random(size).NextBytes(data);
        File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>IProgress yang langsung dipanggil, tanpa SynchronizationContext.</summary>
    private sealed class SyncProgress(Action<DeviceCopyProgress> report) : IProgress<DeviceCopyProgress>
    {
        public void Report(DeviceCopyProgress value) => report(value);
    }
}
