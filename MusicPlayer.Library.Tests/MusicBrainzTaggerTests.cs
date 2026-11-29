namespace MusicPlayer.Library.Tests;

/// <summary>Mencocokkan file dengan lagu di rilis MusicBrainz yang dipilih pengguna (lihat MusicBrainzTagger.Match).</summary>
public sealed class MusicBrainzTaggerTests
{
    [Fact]
    public void SongFromAnAlbum_MatchesTheSingleRelease_EvenWithARomajiTitle()
    {
        // Track 9 album "Hisshi" berjudul romaji, dicocokkan dengan single-nya yang berjudul Jepang
        var file = new MatchFile("a.flac", 1, 9, "Jack Pot Sad Girl", TimeSpan.FromSeconds(203));
        var release = Release(Track(1, "ジャックポットサッドガール", 203_500));

        var match = Assert.Single(MusicBrainzTagger.Match([file], release));

        Assert.NotNull(match.Track);
    }

    [Fact]
    public void SingleReleaseWithAVeryDifferentLength_IsNotMatched()
    {
        var file = new MatchFile("a.flac", 1, 9, "Jack Pot Sad Girl", TimeSpan.FromSeconds(203));
        var release = Release(Track(1, "ジャックポットサッドガール", 260_000)); // versi lain

        Assert.Null(Assert.Single(MusicBrainzTagger.Match([file], release)).Track);
    }

    [Fact]
    public void SameIsrc_Matches_WhateverTheTitleAndNumber()
    {
        var file = new MatchFile("a.flac", 1, 9, "Jack Pot Sad Girl", TimeSpan.Zero) { Isrc = "JPJ222001563" };
        var other = new MatchFile("b.flac", 1, 1, "Something Else", TimeSpan.Zero);
        var release = Release(Track(1, "ジャックポットサッドガール", null, "JPJ222001563"), Track(2, "インスト", null));

        var matches = MusicBrainzTagger.Match([file, other], release);

        Assert.Equal(1, matches[0].Track?.Position);
    }

    [Fact]
    public void AlbumTracks_StillNeedAClue()
    {
        // Beberapa file ke album: tanpa nomor, judul, atau ISRC yang cocok, file tidak dipasangkan sembarangan
        var file = new MatchFile("a.flac", 1, 9, "Jack Pot Sad Girl", TimeSpan.FromSeconds(203));
        var other = new MatchFile("b.flac", 1, 10, "Other", TimeSpan.FromSeconds(100));
        var release = Release(Track(1, "ジャックポットサッドガール", 203_000), Track(2, "インスト", 100_000));

        Assert.All(MusicBrainzTagger.Match([file, other], release), m => Assert.Null(m.Track));
    }

    private static MbTrack Track(int position, string title, int? lengthMs, params string[] isrcs) =>
        new($"t{position}", position, position.ToString(), title, lengthMs, [], $"r{position}", isrcs);

    private static MbRelease Release(params MbTrack[] tracks) =>
        new("rel", "Single", [], null, null, null, null, null, null, null, null, "Single", [], null, [],
            [new MbMedium(1, "Digital Media", null, tracks.Length, tracks)], false, 100);
}
