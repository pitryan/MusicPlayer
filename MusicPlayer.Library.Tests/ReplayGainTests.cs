namespace MusicPlayer.Library.Tests;

/// <summary>ReplayGain: membaca tag dari file sungguhan (salinan dari TestData/Tags), dan memilih gain untuk tiap mode.</summary>
public sealed class ReplayGainTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MusicPlayer.Library.Tests", Guid.NewGuid().ToString("N"));

    public ReplayGainTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("silence.flac")]
    [InlineData("silence.mp3")]
    [InlineData("silence.m4a")]
    public void Read_FindsTheTagsWrittenByOtherApps(string fixture)
    {
        string path = Copy(fixture);
        using (var file = TagLib.File.Create(path))
        {
            file.Tag.ReplayGainTrackGain = -7.25;
            file.Tag.ReplayGainTrackPeak = 0.988;
            file.Tag.ReplayGainAlbumGain = -6.5;
            file.Tag.ReplayGainAlbumPeak = 1.0;
            file.Save();
        }

        var tags = ReplayGain.Read(path);

        Assert.Equal(-7.25, tags.TrackGain!.Value, 2);
        Assert.Equal(0.988, tags.TrackPeak!.Value, 3);
        Assert.Equal(-6.5, tags.AlbumGain!.Value, 2);
        Assert.Equal(1.0, tags.AlbumPeak!.Value, 3);
    }

    [Fact]
    public void Read_WithoutTags_OrMissingFile_IsEmpty()
    {
        Assert.Equal(ReplayGainTags.None, ReplayGain.Read(Copy("silence.flac")));
        Assert.Equal(ReplayGainTags.None, ReplayGain.Read(Path.Combine(_folder, "missing.flac")));
    }

    [Fact]
    public void Off_OrNoMatchingTag_LeavesTheSamplesUnchanged()
    {
        var tags = new ReplayGainTags(-6, 0.9, -5, 0.95);

        Assert.Null(ReplayGain.Choose(tags, ReplayGainMode.Off));
        Assert.Null(ReplayGain.Choose(ReplayGainTags.None, ReplayGainMode.Track));
        Assert.Null(ReplayGain.Choose(ReplayGainTags.None, ReplayGainMode.Album));
    }

    [Fact]
    public void Track_And_Album_UseTheirOwnTag()
    {
        var tags = new ReplayGainTags(-6, 0.9, -3, 0.95);

        var track = ReplayGain.Choose(tags, ReplayGainMode.Track)!;
        var album = ReplayGain.Choose(tags, ReplayGainMode.Album)!;

        Assert.False(track.FromAlbum);
        Assert.Equal(0.501, track.Factor, 3); // −6 dB
        Assert.True(album.FromAlbum);
        Assert.Equal(0.708, album.Factor, 3); // −3 dB
    }

    [Fact]
    public void Album_WithoutAlbumGain_FallsBackToTrackGain()
    {
        var choice = ReplayGain.Choose(new ReplayGainTags(-4, null, null, null), ReplayGainMode.Album)!;

        Assert.False(choice.FromAlbum);
        Assert.Equal(-4, choice.GainDb);
    }

    [Fact]
    public void PositiveGain_IsLimitedByThePeak_SoNothingClips()
    {
        // +6 dB (×2) dengan peak 0.8 akan melewati skala penuh: dibatasi jadi ×1.25
        var choice = ReplayGain.Choose(new ReplayGainTags(6, 0.8, null, null), ReplayGainMode.Track)!;

        Assert.True(choice.LimitedByPeak);
        Assert.Equal(1.25f, choice.Factor, 3);
    }

    [Fact]
    public void Album_WithoutAlbumPeak_IsLimitedByTheTrackPeak()
    {
        var choice = ReplayGain.Choose(new ReplayGainTags(6, 0.8, 6, null), ReplayGainMode.Album)!;

        Assert.True(choice.FromAlbum);
        Assert.Equal(1.25f, choice.Factor, 3);
    }

    [Fact]
    public void PositiveGain_WithoutPeak_IsCapped()
    {
        var choice = ReplayGain.Choose(new ReplayGainTags(40, null, null, null), ReplayGainMode.Track)!;

        Assert.Equal(ReplayGain.MaxGainDb, choice.GainDb);
        Assert.False(choice.LimitedByPeak);
    }

    private string Copy(string fixture)
    {
        string path = Path.Combine(_folder, fixture);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", fixture), path);
        return path;
    }
}
