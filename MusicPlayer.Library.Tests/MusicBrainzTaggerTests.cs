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

    [Fact]
    public void Credits_ComeFromTheRelease_TheRecording_AndItsWork_LikePicard()
    {
        var producer = Artist("p", "Producer P", "P, Producer");
        var composer = Artist("c", "作曲家", "Sakkyokuka");
        var lyricist = Artist("l", "Lyricist L", "L, Lyricist");
        var track = Track(1, "Song", null) with
        {
            Relations =
            [
                new MbRelation("producer", producer, null), // juga di rilis: tidak ditulis dua kali
                new MbRelation("mix", Artist("m", "Mixer M", "M, Mixer"), null),
                new MbRelation("instrument arranger", Artist("a", "Arranger A", "A, Arranger"), null),
                new MbRelation("mastering", Artist("x", "Mastering X", "X, Mastering"), null), // Picard tidak menulisnya
            ],
            Works = [new MbWork("w1", "Song", [new MbRelation("composer", composer, null), new MbRelation("lyricist", lyricist, "L.L.")])],
        };
        var release = Release(track) with { Relations = [new MbRelation("producer", producer, null)] };

        var tags = MusicBrainzTagger.BuildTags(release, release.Media[0], track, preferEnglishNames: false);

        Assert.Equal("Producer P", tags["producer"]);
        Assert.Equal("Mixer M", tags["mixer"]);
        Assert.Equal("Arranger A", tags["arranger"]);
        Assert.Equal("作曲家", tags["composer"]);
        Assert.Equal("Sakkyokuka", tags["composersort"]);
        Assert.Equal("L.L.", tags["lyricist"]); // nama yang tercetak ("credited as")
        Assert.Equal("w1", tags["musicbrainz_workid"]);
        Assert.False(tags.ContainsKey("engineer"));
    }

    [Fact]
    public void MissingCreditsAndGenres_KeepWhatTheFileHas_ButTheOldWorkIdIsCleared()
    {
        var track = Track(1, "Song", null);
        var release = Release(track);

        var tags = MusicBrainzTagger.BuildTags(release, release.Media[0], track, preferEnglishNames: false);

        Assert.False(tags.ContainsKey("composer"));
        Assert.False(tags.ContainsKey("lyricist"));
        Assert.False(tags.ContainsKey("genre"));
        Assert.Equal("", tags["musicbrainz_workid"]);
    }

    [Fact]
    public void Composer_UsesTheEnglishName_WhenTheSameArtistIsCreditedWithAnAlias()
    {
        // Artis di relasi datang tanpa alias; alias-nya diambil dari kredit rilis
        var credited = new MbArtist("n", "25時、ナイトコードで。", "25-ji, Night Code de.", [new MbAlias("Nightcord at 25:00", "Nightcord at 25:00", "en", true)]);
        var bare = Artist("n", "25時、ナイトコードで。", "25-ji, Night Code de.");
        var track = Track(1, "Song", null) with { Works = [new MbWork("w", "Song", [new MbRelation("composer", bare, null)])] };
        var release = Release(track) with { Credits = [new MbCredit("25時、ナイトコードで。", "", credited)] };

        var tags = MusicBrainzTagger.BuildTags(release, release.Media[0], track, preferEnglishNames: true);

        Assert.Equal("Nightcord at 25:00", tags["composer"]);
    }

    [Fact]
    public void Writer_IsItsOwnField_AndShowsInTheLyricsCredits()
    {
        var track = Track(1, "Song", null) with
        {
            Works = [new MbWork("w", "Song", [new MbRelation("writer", Artist("a", "A", "A"), null), new MbRelation("writer", Artist("b", "B", "B"), null)])],
        };
        var release = Release(track);

        var tags = MusicBrainzTagger.BuildTags(release, release.Media[0], track, preferEnglishNames: false);

        Assert.Equal("A; B", tags["writer"]);
        Assert.Equal("Written by: A, B", SongCredits.WrittenBy(null, null, tags["writer"]));
    }

    [Fact]
    public void Genres_AreTheMostVotedOnes_AcrossReleaseAndRecording()
    {
        // Seperti Picard: suara dijumlahkan, lalu hanya genre dengan minimal 90% suara genre teratas
        var track = Track(1, "Song", null) with { Genres = [new MbGenre("alternative rock", 7), new MbGenre("rock", 4)] };
        var release = Release(track) with
        {
            Genres = [new MbGenre("rock", 14), new MbGenre("alternative rock", 28), new MbGenre("art rock", 15)],
        };

        Assert.Equal(["Alternative Rock"], MusicBrainzTagger.TopGenres(release, track));

        // Juga seperti Picard: huruf awal setiap kata kapital, urut abjad (bukan menurut jumlah suara)
        var tied = release with { Genres = [new MbGenre("j-pop", 2), new MbGenre("anime", 2)] };
        Assert.Equal("Anime; J-Pop", MusicBrainzTagger.BuildTags(tied, tied.Media[0], Track(1, "Song", null), false)["genre"]);
        Assert.False(MusicBrainzTagger.BuildTags(tied, tied.Media[0], Track(1, "Song", null), false, includeGenres: false).ContainsKey("genre"));
    }

    [Fact]
    public void InstrumentalVersion_GetsTheComposerButNotTheLyricist()
    {
        // Seperti Picard: rekaman instrumental membawakan work yang sama, tapi tanpa lirik
        var work = new MbWork("w", "Song",
            [new MbRelation("composer", Artist("c", "Composer", "Composer"), null), new MbRelation("lyricist", Artist("l", "Lyricist", "Lyricist"), null)]);
        var instrumental = Track(2, "Song (instrumental)", null) with { Works = [work with { Instrumental = true }] };
        var vocal = Track(1, "Song", null) with { Works = [work] };
        var release = Release(vocal, instrumental);

        var tags = MusicBrainzTagger.BuildTags(release, release.Media[0], instrumental, preferEnglishNames: false);

        Assert.Equal("Composer", tags["composer"]);
        Assert.False(tags.ContainsKey("lyricist"));
        Assert.Equal("Lyricist", MusicBrainzTagger.BuildTags(release, release.Media[0], vocal, false)["lyricist"]);
    }

    [Fact]
    public void RecordingRelationsLeftOut_KeepTheCreditsAndWorkIdInTheFile()
    {
        // Rilis yang sangat besar: MusicBrainz tidak mengirim relasi rekamannya, jadi relasi rilis saja akan memotong daftar
        // producer yang lebih lengkap di file, dan ID work kosong akan menghapus yang ada
        var track = Track(1, "Song", null) with { RelationsMissing = true };
        var release = Release(track) with { Relations = [new MbRelation("producer", Artist("p", "Release Producer", "P"), null)] };

        var tags = MusicBrainzTagger.BuildTags(release, release.Media[0], track, preferEnglishNames: false);

        Assert.False(tags.ContainsKey("producer"));
        Assert.False(tags.ContainsKey("musicbrainz_workid"));
        Assert.Equal("Song", tags["title"]);
    }

    [Fact]
    public void ChorusMaster_IsNotTheConductor_LikePicard()
    {
        var track = Track(1, "Song", null) with
        {
            Relations =
            [
                new MbRelation("conductor", Artist("c", "Real Conductor", "C"), null),
                new MbRelation("chorus master", Artist("m", "Chorus Master", "M"), null),
            ],
        };
        var release = Release(track);

        Assert.Equal("Real Conductor", MusicBrainzTagger.BuildTags(release, release.Media[0], track, false)["conductor"]);
        var onlyChorus = track with { Relations = [track.Relations[1]] };
        Assert.False(MusicBrainzTagger.BuildTags(release, release.Media[0], onlyChorus, false).ContainsKey("conductor"));
    }

    [Fact]
    public void DjMixOfOneDisc_IsOnlyOnThatDisc()
    {
        var disc1 = Track(1, "One", null);
        var disc2 = Track(1, "Two", null) with { Id = "t2" };
        var release = Release(disc1) with
        {
            Media = [new MbMedium(1, "CD", null, 1, [disc1]), new MbMedium(2, "CD", null, 1, [disc2])],
            Relations =
            [
                new MbRelation("mix-DJ", Artist("a", "DJ One", "A"), null) { Attributes = ["medium 1"] },
                new MbRelation("mix-DJ", Artist("b", "Frankmusik", "B"), null) { Attributes = ["medium 2"] },
                new MbRelation("mix-DJ", Artist("c", "Whole Release", "C"), null),
            ],
        };

        Assert.Equal("DJ One; Whole Release", MusicBrainzTagger.BuildTags(release, release.Media[0], disc1, false)["djmixer"]);
        Assert.Equal("Frankmusik; Whole Release", MusicBrainzTagger.BuildTags(release, release.Media[1], disc2, false)["djmixer"]);
    }

    [Theory]
    [InlineData("j-pop", "J-Pop")]
    [InlineData("r&b", "R&B")]
    [InlineData("hip hop", "Hip Hop")]
    [InlineData("rock'n'roll", "Rock'n'roll")]
    [InlineData("80s", "80s")]
    [InlineData("", "")]
    public void TitleCase_IsLikePicard(string name, string expected) => Assert.Equal(expected, MusicBrainzTagger.TitleCase(name));

    private static MbArtist Artist(string id, string name, string sortName) => new(id, name, sortName, []);

    private static MbTrack Track(int position, string title, int? lengthMs, params string[] isrcs) =>
        new($"t{position}", position, position.ToString(), title, lengthMs, [], $"r{position}", isrcs);

    private static MbRelease Release(params MbTrack[] tracks) =>
        new("rel", "Single", [], null, null, null, null, null, null, null, null, "Single", [], null, [],
            [new MbMedium(1, "Digital Media", null, tracks.Length, tracks)], false, 100);
}
