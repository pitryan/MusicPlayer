using System.Text;
using Microsoft.Data.Sqlite;

namespace MusicPlayer.Library.Tests;

/// <summary>
/// Library Health "Missing credits and genres" (MusicBrainzGaps): hanya field yang kosong yang diisi dari rilis MusicBrainz
/// di tag lagu itu. Tes yang menulis file memakai salinan dari TestData/Tags di folder sementaranya sendiri.
/// </summary>
public sealed class MusicBrainzGapsTests : IDisposable
{
    private const string ReleaseId = "0c4d9a52-5d7f-4b7b-9b8d-3a1f2b6c7d8e";
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MusicPlayer.Library.Tests", Guid.NewGuid().ToString("N"));

    public MusicBrainzGapsTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        TestDatabase.ClearPool(Path.Combine(_folder, "library.db"));
        try
        {
            // Atribut read-only dibuang dulu, karena file read-only tidak bisa dihapus
            foreach (string file in Directory.EnumerateFiles(_folder))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Copy(string fixture, string? name = null)
    {
        string path = Path.Combine(_folder, name ?? fixture);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", fixture), path);
        return path;
    }

    // ── Membaca lagu ────────────────────────────────────────

    [Fact]
    public void Read_FindsTheReleaseAndTheEmptyFields()
    {
        string path = Copy("silence.flac");
        TagEditor.Write(path, new Dictionary<string, string>
        {
            ["musicbrainz_albumid"] = ReleaseId.ToUpperInvariant(),
            ["musicbrainz_trackid"] = "t1",
            ["tracknumber"] = "3",
            ["artist"] = "Artist",
            ["composer"] = "Composer",
            ["genre"] = "J-Pop",
        });

        var song = MusicBrainzGaps.Read(path);

        Assert.NotNull(song);
        Assert.Equal(ReleaseId, song.ReleaseId); // bentuk baku, huruf kecil
        Assert.Equal(("t1", 3, "Artist"), (song.TrackId, song.Track, song.Artist));
        Assert.DoesNotContain("composer", song.Empty);
        Assert.DoesNotContain("genre", song.Empty);
        Assert.Contains("lyricist", song.Empty);
        Assert.Equal(MbSongProblem.None, song.Problem);
        Assert.True(song.CanFill);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("00000000-0000-0000-0000-000000000000")] // ditolak MusicBrainz dengan 400
    [InlineData("not an id")]
    public void Read_SongWithoutAValidMusicBrainzRelease_IsNull(string? releaseId)
    {
        string path = Copy("silence.flac");
        TagEditor.Write(path, new Dictionary<string, string> { ["title"] = "Song", ["musicbrainz_albumid"] = releaseId ?? "" });

        Assert.Null(MusicBrainzGaps.Read(path));
    }

    [Fact]
    public void Read_FieldsTheFormatCantStore_AreNotGaps()
    {
        // M4A tidak punya tempat untuk Arranger (TagFields): kalau dihitung kosong, lagunya tercantum lagi setiap kali
        string path = Copy("silence.m4a");
        TagEditor.Write(path, new Dictionary<string, string> { ["musicbrainz_albumid"] = ReleaseId });

        var song = MusicBrainzGaps.Read(path);

        Assert.NotNull(song);
        Assert.DoesNotContain("arranger", song.Empty);
        Assert.Contains("producer", song.Empty);
    }

    [Fact]
    public void Read_GenreOnlyInTheOldId3v1Tag_CountsAsFilled()
    {
        // Library dan editor tag menampilkan genre ID3v1 kalau ID3v2 kosong; mengisinya akan menimpa genre yang terlihat
        string path = Copy("silence.mp3");
        TagEditor.Write(path, new Dictionary<string, string> { ["musicbrainz_albumid"] = ReleaseId, ["genre"] = "" });
        using (var file = TagLib.File.Create(path))
        {
            var id3v1 = file.GetTag(TagLib.TagTypes.Id3v1, true);
            id3v1.Genres = ["Pop"];
            file.Save();
        }

        var song = MusicBrainzGaps.Read(path);

        Assert.NotNull(song);
        Assert.DoesNotContain("genre", song.Empty);
    }

    [Fact]
    public void Read_M4aGenreOnlyInTheGnreAtom_CountsAsFilled()
    {
        // iTunes menyimpan genre sebagai nomor di atom "gnre"; library menampilkannya
        string path = Copy("silence.m4a");
        TagEditor.Write(path, new Dictionary<string, string> { ["musicbrainz_albumid"] = ReleaseId, ["genre"] = "" });
        using (var file = TagLib.File.Create(path))
        {
            var apple = (TagLib.Mpeg4.AppleTag)file.GetTag(TagLib.TagTypes.Apple, true);
            apple.ClearData(TagLib.ByteVector.FromString("©gen", TagLib.StringType.Latin1));
            apple.SetData(TagLib.ByteVector.FromString("gnre", TagLib.StringType.Latin1), new TagLib.ByteVector([0, 18]),
                (uint)TagLib.Mpeg4.AppleDataBox.FlagType.ContainsData);
            file.Save();
        }

        var song = MusicBrainzGaps.Read(path);

        Assert.NotNull(song);
        Assert.DoesNotContain("genre", song.Empty);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Read_Id3v23Tags_AreNotFilled(bool withCreditList)
    {
        // TagLib tidak bisa membaca IPLS (daftar kredit ID3v2.3): kreditnya terbaca kosong, dan menyimpannya sebagai
        // ID3v2.4 menghapusnya. Tag ID3v2.3 tanpa IPLS juga dilewati: nama berisi "/" ("AC/DC") terpecah saat disimpan.
        // Tulis dulu file lain lewat editor, supaya TagLib.Id3v2.Tag.ForceDefaultVersion menyala seperti di aplikasi.
        TagEditor.Write(Copy("silence.mp3", "other.mp3"), new Dictionary<string, string> { ["title"] = "Other" });
        string path = Path.Combine(_folder, "v23.mp3");
        var frames = new List<byte[]>
        {
            Id3v23Frame("TIT2", Latin1("Song")),
            Id3v23Frame("TPE1", Latin1("AC/DC")),
            Id3v23Frame("TXXX", Latin1("MusicBrainz Album Id", ReleaseId)),
        };
        if (withCreditList)
            frames.Add(Id3v23Frame("IPLS", Latin1("producer", "Jane Doe", "engineer", "Bob Roe", "")));
        File.WriteAllBytes(path, [.. Id3v23(frames), .. WithoutId3(File.ReadAllBytes(Copy("silence.mp3", "audio.mp3")))]);

        var song = MusicBrainzGaps.Read(path);

        Assert.NotNull(song);
        Assert.Equal(MbSongProblem.OldId3Tag, song.Problem);
        Assert.False(song.CanFill);
        Assert.Empty(MusicBrainzGaps.Due([song], new Dictionary<string, MbCheckRecord>(), Now));
    }

    [Theory]
    [InlineData("plain sizes")]
    [InlineData("Tit2")]
    public void Read_Id3v24TagTagLibCantReadToTheEnd_IsDamaged_AndNeverWritten(string damage)
    {
        // Ukuran frame v2.4 yang tidak syncsafe (bug iTunes lama), atau ID frame yang tidak sah: TagLib berhenti di situ tanpa
        // pesan, jadi komposer dan genre setelahnya terbaca kosong, dan menyimpan akan membuang semuanya, juga sisa cover-nya
        string path = Path.Combine(_folder, "damaged.mp3");
        var cover = new byte[300];
        var frames = new List<byte[]>
        {
            Id3v24Frame("TIT2", Latin1("Song")),
            Id3v24Frame("TXXX", Latin1("MusicBrainz Album Id", ReleaseId)),
            damage == "Tit2" ? Id3v24Frame("Tit2", Latin1("Bad")) : Id3v24Frame("APIC", [0, .. "image/jpeg\0"u8, 3, 0, .. cover], plainSize: true),
            Id3v24Frame("TCOM", Latin1("Real Composer")),
            Id3v24Frame("TCON", Latin1("Real Genre")),
        };
        File.WriteAllBytes(path, [.. Id3v24(frames), .. WithoutId3(File.ReadAllBytes(Copy("silence.mp3", "audio.mp3")))]);
        byte[] before = File.ReadAllBytes(path);

        Assert.False(Id3TagCheck.ReadsCompletely(path));
        var song = MusicBrainzGaps.Read(path);
        Assert.Equal(MbSongProblem.DamagedTag, song?.Problem);
        Assert.False(song!.CanFill);
        Assert.Throws<InvalidDataException>(() => TagEditor.Write(path, new Dictionary<string, string> { ["composer"] = "MB Composer" }));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void Id3TagCheck_TagsTagLibWrote_AndSongsWithoutId3_ReadCompletely()
    {
        string mp3 = Copy("silence.mp3");
        TagEditor.Write(mp3, new Dictionary<string, string> { ["musicbrainz_albumid"] = ReleaseId, ["composer"] = "C", ["lyrics"] = new string('x', 500) });
        Assert.True(Id3TagCheck.ReadsCompletely(mp3));
        Assert.Equal(MbSongProblem.None, MusicBrainzGaps.Read(mp3)?.Problem);
        Assert.True(Id3TagCheck.ReadsCompletely(Copy("silence.flac")));
        Assert.True(Id3TagCheck.ReadsCompletely(Copy("silence.m4a")));

        // Frame berukuran nol dan ID yang tidak dikenal tetap terbaca TagLib
        string path = Path.Combine(_folder, "odd.mp3");
        File.WriteAllBytes(path, [.. Id3v24([Id3v24Frame("TIT2", Latin1("Song")), Id3v24Frame("XYZW", []), Id3v24Frame("TCOM", Latin1("C"))]),
            .. WithoutId3(File.ReadAllBytes(Copy("silence.mp3", "audio.mp3")))]);
        Assert.True(Id3TagCheck.ReadsCompletely(path));
    }

    [Fact]
    public void Read_ReadOnlyFile_IsNotFilled()
    {
        string path = Copy("silence.flac");
        TagEditor.Write(path, new Dictionary<string, string> { ["musicbrainz_albumid"] = ReleaseId });
        File.SetAttributes(path, FileAttributes.ReadOnly);

        Assert.Equal(MbSongProblem.ReadOnly, MusicBrainzGaps.Read(path)?.Problem);
    }

    [Fact]
    public void ReadAll_ListsSongsWithoutAReleaseAndFilesThatCantBeRead()
    {
        string tagged = Copy("silence.flac");
        TagEditor.Write(tagged, new Dictionary<string, string> { ["musicbrainz_albumid"] = ReleaseId });
        string untagged = Copy("silence.mp3");
        string missing = Path.Combine(_folder, "gone.flac");
        var reported = new List<int>();

        var read = MusicBrainzGaps.ReadAll([untagged, missing, tagged], new SynchronousProgress(reported.Add));

        Assert.Equal(tagged, Assert.Single(read.Songs).Path);
        Assert.Equal(untagged, Assert.Single(read.NotTagged));
        Assert.Equal(missing, Assert.Single(read.Unreadable));
        Assert.Equal(3, reported.Last());
    }

    private sealed class SynchronousProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    // ── Lagu di rilisnya ────────────────────────────────────

    [Fact]
    public void FindTrack_ByReleaseTrackId_ThenRecordingId()
    {
        var release = Release(Track("t1", "r1", 1, "One"), Track("t2", "r2", 2, "Two"));

        Assert.Equal("t2", MusicBrainzGaps.FindTrack(release, Song(trackId: "T2", recordingId: "r1"))?.Track.Id);
        Assert.Equal("t1", MusicBrainzGaps.FindTrack(release, Song(trackId: "gone", recordingId: "R1"))?.Track.Id);
    }

    [Fact]
    public void FindTrack_SameRecordingTwice_PrefersTheTrackNumber()
    {
        // Credits dan genre datang dari rekamannya, jadi track mana pun dari rekaman itu memberi isi yang sama
        var release = Release(Track("t1", "r1", 1, "Song"), Track("t2", "r1", 2, "Song (reprise)"));

        Assert.Equal("t2", MusicBrainzGaps.FindTrack(release, Song(recordingId: "r1", track: 2))?.Track.Id);
        Assert.Equal("t1", MusicBrainzGaps.FindTrack(release, Song(recordingId: "r1", track: 9))?.Track.Id);
    }

    [Fact]
    public void FindTrack_ByNumber_OnlyWithTheSameTitle()
    {
        // ID track berubah setelah rilisnya disunting di MusicBrainz: nomor saja tidak cukup, judulnya juga harus sama
        var release = Release(Track("new1", "new-r1", 1, "Idol"), Track("new2", "new-r2", 2, "Monster"));

        Assert.Equal("new2", MusicBrainzGaps.FindTrack(release, Song(trackId: "old2", track: 2, title: "monster"))?.Track.Id);
        Assert.Null(MusicBrainzGaps.FindTrack(release, Song(trackId: "old2", track: 2, title: "Racing into the Night")));
        Assert.Null(MusicBrainzGaps.FindTrack(release, Song(trackId: "old2", track: 2, title: "")));
    }

    // ── Yang diisi ──────────────────────────────────────────

    [Fact]
    public void Fill_OnlyTheEmptyFields_WithTheComposerSortAndWorkId()
    {
        var track = Track("t1", "r1", 1, "Song") with
        {
            Works =
            [
                new MbWork("w1", "Song",
                [
                    new MbRelation("composer", new MbArtist("c", "Composer", "Composer, The", []), null),
                    new MbRelation("lyricist", new MbArtist("l", "Lyricist", "Lyricist", []), null),
                ]),
            ],
            Genres = [new MbGenre("j-pop", 3)],
        };
        var release = Release(track);
        var song = Song(trackId: "t1", empty: ["composer", "composersort", "musicbrainz_workid", "arranger"]);

        var changes = MusicBrainzGaps.Fill(song, release, release.Media[0], track, preferEnglishNames: false);

        // Lyricist dan genre sudah ada di file: tidak diganti. Arranger kosong tapi MusicBrainz tidak punya.
        Assert.Equal(new Dictionary<string, string>
        {
            ["composer"] = "Composer",
            ["composersort"] = "Composer, The",
            ["musicbrainz_workid"] = "w1",
        }, changes);
    }

    [Fact]
    public void Fill_NothingVisible_WritesNothing_NotEvenTheWorkId()
    {
        var track = Track("t1", "r1", 1, "Song") with { Works = [new MbWork("w1", "Song", [])] };
        var release = Release(track);

        Assert.Empty(MusicBrainzGaps.Fill(Song(trackId: "t1", empty: ["composer", "musicbrainz_workid"]), release,
            release.Media[0], track, preferEnglishNames: false));
    }

    [Theory]
    [InlineData("米津玄師", true, "米津玄師")]          // file memakai nama asli: tidak diganti ke bahasa Inggris
    [InlineData("Kenshi Yonezu", false, "Kenshi Yonezu")] // file memakai nama bahasa Inggris
    [InlineData("Someone Else", true, "Kenshi Yonezu")]   // tidak bisa ditentukan: menurut pengaturannya
    public void Fill_WritesNamesTheWayTheFileAlreadyDoes(string fileArtist, bool preferEnglishNames, string expectedComposer)
    {
        var yonezu = new MbArtist("y", "米津玄師", "Yonezu, Kenshi", [new MbAlias("Kenshi Yonezu", "Yonezu, Kenshi", "en", true)]);
        var track = Track("t1", "r1", 1, "Lemon") with
        {
            Works = [new MbWork("w", "Lemon", [new MbRelation("composer", new MbArtist("y", "米津玄師", "Yonezu, Kenshi", []), null)])],
        };
        var release = Release(track) with { Credits = [new MbCredit("米津玄師", "", yonezu)] };
        var song = Song(trackId: "t1", empty: ["composer"]) with { Artist = fileArtist };

        var changes = MusicBrainzGaps.Fill(song, release, release.Media[0], track, preferEnglishNames);

        Assert.Equal(expectedComposer, changes["composer"]);
    }

    [Fact]
    public void Check_SplitsFillsFromSongsNotOnTheRelease()
    {
        var track = Track("t1", "r1", 1, "Song") with { Relations = [new MbRelation("producer", new MbArtist("p", "P", "P", []), null)] };
        var release = Release(track, Track("t2", "r2", 2, "Other"));
        var filled = Song(trackId: "t1", empty: ["producer"]);
        var nothing = Song(trackId: "t2", empty: ["producer"]);
        var missing = Song(trackId: "gone", recordingId: "gone", track: 7, empty: ["producer"]);

        var check = MusicBrainzGaps.Check(release, ReleaseId, [filled, nothing, missing], preferEnglishNames: false);

        var fill = Assert.Single(check.Fills);
        Assert.Equal(("P", "t1"), (fill.Changes["producer"], fill.TrackId));
        Assert.Same(missing, Assert.Single(check.NotFound));
        Assert.Equal(["t1", "t2", "gone"], check.Songs.Keys);
        Assert.Equal(["producer"], check.Songs["t1"]);
        Assert.False(check.Done);
        Assert.True(MusicBrainzGaps.Check(release, ReleaseId, [nothing], false).Done);
    }

    [Fact]
    public void Check_ReleaseWhoseRecordingRelationsWereLeftOut_IsNeverDone()
    {
        // MusicBrainz melewati relasi rekaman untuk rilis dengan lebih dari 500 rekaman: "tidak ada credits" tidak bisa dipercaya
        var track = Track("t1", "r1", 1, "Song") with { RelationsMissing = true, Genres = [new MbGenre("rock", 5)] };
        var release = Release(track);

        var check = MusicBrainzGaps.Check(release, ReleaseId, [Song(trackId: "t1", empty: ["composer", "genre"])], false);

        Assert.True(check.TooLarge);
        Assert.Empty(check.Fills);
        Assert.False(check.Done);
        Assert.False(MusicBrainzGaps.DoneAfterFill(check, new HashSet<string>(), new HashSet<string>()));
    }

    // ── Tepat sebelum disimpan ──────────────────────────────

    [Fact]
    public void StillEmpty_SkipsWhatWasFilledMeanwhile()
    {
        var fill = new MbGapFill("a.flac", ReleaseId, new Dictionary<string, string>
        {
            ["composer"] = "C", ["composersort"] = "C", ["lyricist"] = "L", ["musicbrainz_workid"] = "w",
        }) { TrackId = "t1", Disc = 1, Track = 1 };

        // Komposer diketik sendiri di editor tag sementara itu: komposer dan urutannya tidak ditulis
        var changes = MusicBrainzGaps.StillEmpty(fill, Song(trackId: "t1", empty: ["lyricist", "composersort", "musicbrainz_workid"]));
        Assert.Equal(["lyricist", "musicbrainz_workid"], changes!.Keys.Order());

        // Tinggal ID work: tidak ada yang ditunjukkan ke pengguna, jadi tidak ada yang ditulis
        Assert.Empty(MusicBrainzGaps.StillEmpty(fill, Song(trackId: "t1", empty: ["musicbrainz_workid"])));
    }

    [Fact]
    public void StillEmpty_WritesNothingWhenTheFileIsNowAnotherSong()
    {
        var fill = new MbGapFill("a.flac", ReleaseId, new Dictionary<string, string> { ["lyricist"] = "L" })
        {
            TrackId = "t1",
            RecordingId = "r1",
            Disc = 1,
            Track = 1,
            Title = "Song",
        };
        var same = Song(trackId: "t1", recordingId: "r1", title: "song", empty: ["lyricist"]);

        Assert.NotEmpty(MusicBrainzGaps.StillEmpty(fill, same)!);
        Assert.Null(MusicBrainzGaps.StillEmpty(fill, same with { TrackId = "t2" }));       // track lain di rilis yang sama
        Assert.Null(MusicBrainzGaps.StillEmpty(fill, same with { RecordingId = "r2" }));
        Assert.Null(MusicBrainzGaps.StillEmpty(fill, same with { ReleaseId = Guid.NewGuid().ToString() }));
        Assert.Null(MusicBrainzGaps.StillEmpty(fill, same with { Problem = MbSongProblem.OldId3Tag }));
        Assert.Null(MusicBrainzGaps.StillEmpty(fill, same with { Problem = MbSongProblem.DamagedTag }));
        Assert.Null(MusicBrainzGaps.StillEmpty(fill, null)); // tidak lagi dari MusicBrainz
    }

    [Fact]
    public void StillEmpty_SongMatchedByNumber_WritesNothingWhenItsNumberOrTitleChanged()
    {
        // Lagu tanpa ID track atau rekaman dicocokkan lewat nomor dan judulnya: kalau keduanya berubah sementara itu,
        // isinya milik track lain
        var fill = new MbGapFill("a.flac", ReleaseId, new Dictionary<string, string> { ["composer"] = "Composer of C" })
        {
            Disc = 1,
            Track = 3,
            Title = "Song C",
        };
        var same = Song(track: 3, title: "Song C", empty: ["composer"]);

        Assert.NotEmpty(MusicBrainzGaps.StillEmpty(fill, same)!);
        Assert.Null(MusicBrainzGaps.StillEmpty(fill, same with { Track = 4, Title = "Song D" }));
        Assert.Null(MusicBrainzGaps.StillEmpty(fill, same with { Disc = 2 }));
        Assert.Null(MusicBrainzGaps.StillEmpty(fill, same with { Title = "Song D" }));
    }

    [Fact]
    public void FillingAnMp3_KeepsTheOtherCreditsInTheSameFrame()
    {
        // Arranger, producer, engineer, dan mixer di ID3 ada di satu frame TIPL: mengisi satu peran tidak boleh membuang
        // peran lain yang sudah ada
        string path = Copy("silence.mp3");
        TagEditor.Write(path, new Dictionary<string, string> { ["musicbrainz_albumid"] = ReleaseId, ["producer"] = "Producer" });
        var song = MusicBrainzGaps.Read(path)!;
        var fill = new MbGapFill(path, ReleaseId, new Dictionary<string, string> { ["arranger"] = "Arranger", ["producer"] = "Other" })
        {
            Disc = song.Disc,
            Track = song.Track,
            Title = song.Title,
        };

        TagEditor.Write(path, MusicBrainzGaps.StillEmpty(fill, song)!);

        var tags = TagEditor.Read(path);
        Assert.Equal("Arranger", tags.Get("arranger"));
        Assert.Equal("Producer", tags.Get("producer"));
    }

    // ── Rilis yang sudah diperiksa ──────────────────────────

    [Fact]
    public void Due_SkipsReleasesCheckedRecentlyWithTheSameSongs()
    {
        string recent = Guid.NewGuid().ToString(), grown = Guid.NewGuid().ToString(), old = Guid.NewGuid().ToString(),
            fresh = Guid.NewGuid().ToString();
        var checks = new Dictionary<string, MbCheckRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [recent] = Record(Now.AddDays(-10), ("a", ["lyricist"])),
            [grown] = Record(Now.AddDays(-10), ("b", ["lyricist"])),
            [old] = Record(Now.AddDays(-120), ("c", ["lyricist"])),
        };
        MbTaggedSong[] songs =
        [
            Song(trackId: "f1") with { ReleaseId = fresh },
            Song(trackId: "A") with { ReleaseId = recent },
            Song(trackId: "b") with { ReleaseId = grown },
            Song(trackId: "b2") with { ReleaseId = grown }, // lagu baru dari rilis yang sudah diperiksa
            Song(trackId: "c") with { ReleaseId = old },
            Song(trackId: "x", empty: ["musicbrainz_workid"]) with { ReleaseId = Guid.NewGuid().ToString() }, // tidak ada yang terlihat
            Song(trackId: "f2") with { ReleaseId = fresh, Problem = MbSongProblem.ReadOnly },
        ];

        var due = MusicBrainzGaps.Due(songs, checks, Now);

        Assert.Equal([fresh, grown, old], due.Select(g => g.Key));
        Assert.Equal(["f1"], due[0].Select(s => s.TrackId));
        Assert.Equal(["b", "b2"], due[1].Select(s => s.TrackId));
    }

    [Fact]
    public void Due_ChecksAgainWhenAFieldWasEmptiedOrACopyHasMoreGaps()
    {
        string release = Guid.NewGuid().ToString();
        var checks = new Dictionary<string, MbCheckRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [release] = Record(Now.AddDays(-10), ("t1", ["conductor", "lyricist"])),
        };
        var song = Song(trackId: "t1", empty: ["conductor"]) with { ReleaseId = release };

        // Field yang masih (atau sudah dulu) kosong: tidak perlu dicari lagi
        Assert.Empty(MusicBrainzGaps.Due([song], checks, Now));
        Assert.Empty(MusicBrainzGaps.Due([song with { Empty = new HashSet<string> { "lyricist", "conductor" } }], checks, Now));

        // Komposer dikosongkan sejak itu, atau salinan kedua lagu yang sama tanpa genre: rilisnya diperiksa lagi
        Assert.Single(MusicBrainzGaps.Due([song with { Empty = new HashSet<string> { "composer", "conductor" } }], checks, Now));
        Assert.Single(MusicBrainzGaps.Due([song, song with { Path = "copy.mp3", Empty = new HashSet<string> { "genre" } }], checks, Now));

        // Catatan dari versi sebelumnya (tanpa field-nya): diperiksa lagi sekali
        var oldRecord = new Dictionary<string, MbCheckRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [release] = new(Now.AddDays(-10), new Dictionary<string, IReadOnlySet<string>?> { ["t1"] = null }),
        };
        Assert.Single(MusicBrainzGaps.Due([song], oldRecord, Now));
    }

    [Fact]
    public void DoneAfterFill_OnlyReleasesWithEverythingTickedAndSaved()
    {
        static MbReleaseCheck Check(string id, string[] fills, int notFound = 0) => new(id,
            fills.Select(p => new MbGapFill(p, id, new Dictionary<string, string> { ["lyricist"] = "L" })).ToList(),
            Enumerable.Range(0, notFound).Select(_ => Song()).ToList());
        var selected = new HashSet<string> { "a1", "a2", "u1", "f1", "m1" };
        var failed = new HashSet<string> { "f1" };

        Assert.True(MusicBrainzGaps.DoneAfterFill(Check("all", ["a1", "a2"]), selected, failed));
        Assert.False(MusicBrainzGaps.DoneAfterFill(Check("unticked", ["u1", "u2"]), selected, failed));
        Assert.False(MusicBrainzGaps.DoneAfterFill(Check("failed", ["f1"]), selected, failed));
        Assert.False(MusicBrainzGaps.DoneAfterFill(Check("missing", ["m1"], notFound: 1), selected, failed));
    }

    [Fact]
    public void Database_RemembersCheckedReleasesTheirSongsAndWhatWasEmpty()
    {
        var database = new LibraryDatabase(Path.Combine(_folder, "library.db"));
        database.SaveMusicBrainzChecks([(ReleaseId, Songs(("t1", ["genre"])))], Now.AddDays(-1));
        database.SaveMusicBrainzChecks([(ReleaseId.ToUpperInvariant(), Songs(("t1", ["lyricist", "conductor"]), ("T2", [])))], Now); // rilis yang sama

        var record = Assert.Single(database.GetMusicBrainzChecks()).Value;

        Assert.Equal(Now, record.CheckedUtc);
        Assert.Equal(["T2", "t1"], record.Songs.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["conductor", "lyricist"], record.Songs["t1"]!.Order(StringComparer.Ordinal));
        Assert.Empty(record.Songs["t2"]!); // "t2" sama dengan "T2"
    }

    [Fact]
    public void Database_RowsFromTheEarlierVersion_HaveNoEmptyFields()
    {
        string path = Path.Combine(_folder, "library.db");
        var database = new LibraryDatabase(path);
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO musicbrainz_checks (release_id, checked_utc, songs) VALUES ($id, $now, 't1\nt2')";
            command.Parameters.AddWithValue("$id", ReleaseId);
            command.Parameters.AddWithValue("$now", Now.Ticks);
            command.ExecuteNonQuery();
        }

        var record = Assert.Single(database.GetMusicBrainzChecks()).Value;

        Assert.Equal(["t1", "t2"], record.Songs.Keys.Order(StringComparer.Ordinal));
        Assert.All(record.Songs.Values, Assert.Null);
    }

    // ── Data contoh ─────────────────────────────────────────

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> Songs(params (string Key, string[] Empty)[] songs) =>
        songs.ToDictionary(s => s.Key, s => (IReadOnlySet<string>)s.Empty.ToHashSet());

    private static MbCheckRecord Record(DateTime checkedUtc, params (string Key, string[] Empty)[] songs) =>
        new(checkedUtc, songs.ToDictionary(s => s.Key, s => (IReadOnlySet<string>?)s.Empty.ToHashSet(), StringComparer.OrdinalIgnoreCase));

    private static MbTaggedSong Song(string? trackId = null, string? recordingId = null, int? track = 1, string title = "",
        string[]? empty = null) =>
        new("song.flac", ReleaseId, trackId, recordingId, 1, track, title, (empty ?? ["lyricist"]).ToHashSet());

    private static MbTrack Track(string id, string recordingId, int position, string title) =>
        new(id, position, position.ToString(), title, null, [], recordingId, []);

    private static MbRelease Release(params MbTrack[] tracks) =>
        new(ReleaseId, "Album", [], null, null, null, null, null, null, null, null, "Album", [], null, [],
            [new MbMedium(1, "Digital Media", null, tracks.Length, tracks)], false, 0);

    // Tag ID3v2.3 ditulis byte demi byte, seperti Picard (Write ID3v2.3 tags) atau Mp3tag: TagLib sendiri menulis v2.4
    private static byte[] Id3v23Frame(string id, byte[] data) =>
        [.. Encoding.ASCII.GetBytes(id), (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, 0, 0, .. data];

    private static byte[] Latin1(params string[] parts) => [0, .. Encoding.Latin1.GetBytes(string.Join('\0', parts))];

    private static byte[] Id3v23(IEnumerable<byte[]> frames)
    {
        byte[] body = [.. frames.SelectMany(f => f), .. new byte[256]];
        int size = body.Length;
        return [.. "ID3"u8, 3, 0, 0, (byte)((size >> 21) & 0x7F), (byte)((size >> 14) & 0x7F), (byte)((size >> 7) & 0x7F), (byte)(size & 0x7F), .. body];
    }

    // Tag ID3v2.4: ukuran frame syncsafe, kecuali plainSize (seperti iTunes lama)
    private static byte[] Id3v24Frame(string id, byte[] data, bool plainSize = false)
    {
        int n = data.Length;
        byte[] size = plainSize
            ? [(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n]
            : [(byte)((n >> 21) & 0x7F), (byte)((n >> 14) & 0x7F), (byte)((n >> 7) & 0x7F), (byte)(n & 0x7F)];
        return [.. Encoding.ASCII.GetBytes(id), .. size, 0, 0, .. data];
    }

    private static byte[] Id3v24(IEnumerable<byte[]> frames)
    {
        byte[] body = [.. frames.SelectMany(f => f), .. new byte[256]];
        int size = body.Length;
        return [.. "ID3"u8, 4, 0, 0, (byte)((size >> 21) & 0x7F), (byte)((size >> 14) & 0x7F), (byte)((size >> 7) & 0x7F), (byte)(size & 0x7F), .. body];
    }

    private static byte[] WithoutId3(byte[] mp3)
    {
        if (mp3.Length < 10 || mp3[0] != 'I' || mp3[1] != 'D' || mp3[2] != '3')
            return mp3;
        int size = (mp3[6] << 21) | (mp3[7] << 14) | (mp3[8] << 7) | mp3[9];
        int footer = (mp3[5] & 0x10) != 0 ? 10 : 0;
        return mp3[(10 + size + footer)..];
    }
}
