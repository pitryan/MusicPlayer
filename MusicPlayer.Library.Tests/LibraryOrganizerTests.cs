using Microsoft.Data.Sqlite;

namespace MusicPlayer.Library.Tests;

/// <summary>Nama baru dari tag (LibraryOrganizer.Plan), tanpa menyentuh disk.</summary>
public sealed class LibraryOrganizerPlanTests
{
    private const string Japan = @"D:\music\Japan";

    private static OrganizeTrack Song(string relative, string albumArtist, string album, string title, int? number = 1, int? disc = 1,
        string[]? albumArtists = null, string[]? ids = null) =>
        new(Path.Combine(Japan, relative), Japan)
        {
            AlbumArtist = albumArtist,
            Artist = albumArtist,
            Album = album,
            Title = title,
            TrackNumber = number,
            DiscNumber = disc,
            AlbumArtists = albumArtists ?? [],
            AlbumArtistIds = ids ?? [],
        };

    private static RomajiNames Romaji(params (string Name, string Romaji)[] names) =>
        new(new Dictionary<string, string>(), (name, _) => names.FirstOrDefault(n => n.Name == name).Romaji);

    private static OrganizePlan Plan(RomajiNames romaji, params OrganizeTrack[] tracks) =>
        LibraryOrganizer.Plan(tracks, romaji, fileExists: _ => false);

    private static string Target(OrganizePlan plan, OrganizeTrack track) =>
        plan.Moves.Single(m => m.Source == track.FilePath).Target[(Japan.Length + 1)..];

    [Fact]
    public void Collaboration_GoesUnderTheMainArtist_WithRomaji()
    {
        var song = Song(@"米津玄師 & 宇多田ヒカル\JANE DOE\01 JANE DOE.flac", "米津玄師 & 宇多田ヒカル", "JANE DOE", "JANE DOE",
            albumArtists: ["米津玄師", "宇多田ヒカル"], ids: ["09d4a85c", "b539e453"]);
        string? askedId = null;
        var romaji = new RomajiNames(new Dictionary<string, string>(), (name, id) =>
        {
            askedId = id;
            return name == "米津玄師" ? "Kenshi Yonezu" : null;
        });

        var plan = Plan(romaji, song);

        Assert.Equal(@"米津玄師 (Kenshi Yonezu)\JANE DOE\01 JANE DOE.flac", Target(plan, song));
        Assert.Equal("09d4a85c", askedId);
        var artist = Assert.Single(plan.Artists);
        Assert.Equal(("米津玄師", RomajiSource.MusicBrainz, 1), (artist.Name, artist.Source, artist.Songs));
    }

    [Fact]
    public void LatinNames_StayAsTheyAre_AndFeaturedArtistsAreDropped()
    {
        var lisa = Song(@"LiSA feat. 필릭스\ReawakeR\01 ReawakeR.flac", "LiSA feat. 필릭스", "ReawakeR", "ReawakeR");
        var plan = Plan(Romaji(("LiSA", "Lisa"), ("필릭스", "Felix")), lisa);

        Assert.Equal(@"LiSA\ReawakeR\01 ReawakeR.flac", Target(plan, lisa));
    }

    [Fact]
    public void BandNamesWithAnAmpersand_StayWhole_UnlessTheFirstNameIsAnArtistInTheLibrary()
    {
        var myth = Song(@"MYTH & ROID\HYDRA\01 HYDRA.flac", "MYTH & ROID", "HYDRA", "HYDRA");
        var duet = Song(@"米津玄師 & 宇多田ヒカル\JANE DOE\01 JANE DOE.flac", "米津玄師 & 宇多田ヒカル", "JANE DOE", "JANE DOE");
        var solo = Song(@"米津玄師\Lemon\01 Lemon.flac", "米津玄師", "Lemon", "Lemon");

        var plan = Plan(RomajiNames.None, myth, duet, solo);

        Assert.DoesNotContain(plan.Moves, m => m.Source == myth.FilePath);
        Assert.DoesNotContain(plan.Moves, m => m.Source == solo.FilePath);
        Assert.Equal(2, plan.Unchanged);
        Assert.Equal(@"米津玄師\JANE DOE\01 JANE DOE.flac", Target(plan, duet));
    }

    [Fact]
    public void StaleAlbumArtistsTag_IsIgnored()
    {
        // ALBUMARTISTS dari Picard, lalu album artist diedit: nilai lamanya tidak dipakai
        var song = Song(@"X\A\01 A.flac", "Aimer", "A", "A", albumArtists: ["milet", "Aimer"]);
        Assert.Equal(@"Aimer\A\01 A.flac", Target(Plan(RomajiNames.None, song), song));
    }

    [Fact]
    public void ForbiddenCharacters_BecomeFullWidth_AndFolderNamesDontEndWithADot()
    {
        var question = Song(@"DIALOGUE+\人生イージー_\01 人生イージー_.flac", "DIALOGUE+", "人生イージー?", "人生イージー?");
        var dots = Song(@"MYTH & ROID\L.L.L\01 L.L.L..flac", "MYTH & ROID", "L.L.L.", "L.L.L.");
        var star = Song(@"DECO27\Journey\01 Journey.flac", "DECO*27", "Journey", "Journey");
        var slash = Song(@"Leo／need\x\01 a.flac", "Leo/need", "needLe/ステラ", "needLe: 1/2");

        var plan = Plan(RomajiNames.None, question, dots, star, slash);

        Assert.Equal(@"DIALOGUE+\人生イージー？\01 人生イージー？.flac", Target(plan, question));
        Assert.Equal(@"MYTH & ROID\L.L.L．\01 L.L.L..flac", Target(plan, dots));
        Assert.Equal(@"DECO＊27\Journey\01 Journey.flac", Target(plan, star));
        Assert.Equal(@"Leo／need\needLe／ステラ\01 needLe： 1／2.flac", Target(plan, slash));
    }

    [Fact]
    public void ReservedDeviceNames_AreChanged()
    {
        var song = Song(@"x\y\01 a.flac", "CON", "aux", "Title");
        Assert.Equal(@"CON_\aux_\01 Title.flac", Target(Plan(RomajiNames.None, song), song));
    }

    [Fact]
    public void AlbumWithTwoDiscs_NumbersFilesWithTheDisc_ButOneDiscOfTwoDoesNot()
    {
        var first = Song(@"Aimer\Best\01 a.flac", "Aimer", "Best", "a", 1, 1);
        var second = Song(@"Aimer\Best\01 b.flac", "Aimer", "Best", "b", 1, 2);
        var single = Song(@"Aimer\Deep down\01 Deep down.flac", "Aimer", "Deep down", "Deep down", 1, 1);

        var plan = Plan(RomajiNames.None, first, second, single);

        Assert.Equal(@"Aimer\Best\1-01 a.flac", Target(plan, first));
        Assert.Equal(@"Aimer\Best\2-01 b.flac", Target(plan, second));
        Assert.Equal(1, plan.Unchanged);
    }

    [Fact]
    public void FileName_HasNoFeaturing_AndNoNumberWhenThereIsNone()
    {
        var feat = Song(@"DECO＊27\愛迷エレジー\15 Mozaik Role (feat. GUMI).flac", "DECO*27", "愛迷エレジー", "Mozaik Role (feat. GUMI)", 15);
        var end = Song(@"DECO＊27\愛迷エレジー\x.flac", "DECO*27", "愛迷エレジー", "Song ft. Someone", 3);
        var none = Song(@"DECO＊27\愛迷エレジー\y.flac", "DECO*27", "愛迷エレジー", "No Number", null);

        var plan = Plan(RomajiNames.None, feat, end, none);

        Assert.Equal(@"DECO＊27\愛迷エレジー\15 Mozaik Role.flac", Target(plan, feat));
        Assert.Equal(@"DECO＊27\愛迷エレジー\03 Song.flac", Target(plan, end));
        Assert.Equal(@"DECO＊27\愛迷エレジー\No Number.flac", Target(plan, none));
    }

    [Fact]
    public void UserRomaji_WinsOverTheCurrentFolder_WhichWinsOverMusicBrainz()
    {
        var folder = Song(@"じん (Jin)\ステラ\01 ステラ.flac", "じん", "ステラ", "ステラ");
        var plain = Song(@"ヨルシカ\盗作\14 花に亡霊.flac", "ヨルシカ", "盗作", "花に亡霊", 14);
        var musicBrainz = Romaji(("じん", "Jin (MB)"), ("ヨルシカ", "Yorushika"));

        var auto = Plan(musicBrainz, folder, plain);
        Assert.DoesNotContain(auto.Moves, m => m.Source == folder.FilePath); // sudah "じん (Jin)"
        Assert.Equal(@"ヨルシカ (Yorushika)\盗作\14 花に亡霊.flac", Target(auto, plain));
        Assert.Equal(RomajiSource.Folder, auto.Artists.Single(a => a.Name == "じん").Source);

        var user = Plan(musicBrainz with { Overrides = new Dictionary<string, string> { ["じん"] = "Zin", ["ヨルシカ"] = "" } }, folder, plain);
        Assert.Equal(@"じん (Zin)\ステラ\01 ステラ.flac", Target(user, folder));
        Assert.DoesNotContain(user.Moves, m => m.Source == plain.FilePath); // romaji sengaja dikosongkan: tetap "ヨルシカ"
    }

    [Fact]
    public void CurrentFolderRomaji_IgnoresSpaces_AndRomajiAlreadyInTheNameIsNotRepeated()
    {
        var spaced = Song(@"原口 沙輔 (Haraguchi Sasuke)\イガク\01 イガク.flac", "原口沙輔", "イガク", "イガク");
        var latinFirst = Song(@"TOKOTOKO (西沢さんP)\x\01 a.flac", "TOKOTOKO (西沢さんP)", "x", "a");

        var plan = Plan(Romaji(("TOKOTOKO (西沢さんP)", "TOKOTOKO")), spaced, latinFirst);

        Assert.Equal(@"原口沙輔 (Haraguchi Sasuke)\イガク\01 イガク.flac", Target(plan, spaced));
        Assert.Equal(1, plan.Unchanged); // TOKOTOKO (西沢さんP) tetap
    }

    [Fact]
    public void NoRomaji_KeepsTheJapaneseNameOnly()
    {
        var song = Song(@"x\結束バンド\01 青春コンプレックス.flac", "結束バンド", "結束バンド", "青春コンプレックス");
        Assert.Equal(@"結束バンド\結束バンド\01 青春コンプレックス.flac", Target(Plan(RomajiNames.None, song), song));
    }

    [Fact]
    public void TwoSongsWithTheSameNewName_AreBothSkipped()
    {
        var a = Song(@"A\p\01 Intro.flac", "A", "X", "Intro");
        var b = Song(@"A\q\01 Intro.flac", "A", "X", "Intro");

        var plan = Plan(RomajiNames.None, a, b);

        Assert.Empty(plan.Moves);
        Assert.All(plan.Skipped, s => Assert.Equal(OrganizeProblem.SameTarget, s.Problem));
    }

    [Fact]
    public void ExistingFile_IsNeverATarget_UnlessItMovesAwayInTheSamePlan()
    {
        var a = Song(@"A\X\a.flac", "A", "X", "One");     // → A\X\01 One.flac, yang sekarang dipakai b
        var b = Song(@"A\X\01 One.flac", "A", "X", "Two"); // → A\X\01 Two.flac
        var c = Song(@"A\Y\c.flac", "A", "Y", "Three");   // → A\Y\01 Three.flac, yang dipakai file lain
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { a.FilePath, b.FilePath, c.FilePath, Path.Combine(Japan, @"A\Y\01 Three.flac") };

        var plan = LibraryOrganizer.Plan([a, b, c], RomajiNames.None, fileExists: existing.Contains);

        Assert.Equal(2, plan.Moves.Count);
        Assert.Equal(OrganizeProblem.TargetExists, Assert.Single(plan.Skipped).Problem);
    }

    [Fact]
    public void LyricsOfAnotherFile_AtTheNewPlace_BlockTheMove()
    {
        var song = Song(@"A\X\a.flac", "A", "X", "One");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { song.FilePath, Path.Combine(Japan, @"A\X\01 One.lrc") };

        var plan = LibraryOrganizer.Plan([song], RomajiNames.None, fileExists: existing.Contains);

        Assert.Equal(OrganizeProblem.LyricsExist, Assert.Single(plan.Skipped).Problem);
    }

    [Fact]
    public void MissingTags_AreSkipped_AndScopeLimitsThePlan()
    {
        var untagged = Song(@"x\a.flac", "", "", "") with { Artist = null };
        var aimer = Song(@"Aimer\x\a.flac", "Aimer", "X", "A");
        var lisa = Song(@"LiSA\x\a.flac", "LiSA", "X", "A");

        var plan = LibraryOrganizer.Plan([untagged, aimer, lisa], RomajiNames.None, t => t != lisa, _ => false);

        Assert.Equal(OrganizeProblem.MissingTags, Assert.Single(plan.Skipped).Problem);
        Assert.Equal(aimer.FilePath, Assert.Single(plan.Moves).Source);
        Assert.Equal(["Aimer"], plan.Artists.Select(a => a.Name));
    }

    [Fact]
    public void FolderNameThatOnlyDiffersInCase_IsKept_ButTheFileNameFollowsTheTag()
    {
        var song = Song(@"yoasobi\the book\01 epilogue.flac", "YOASOBI", "THE BOOK", "Epilogue");
        Assert.Equal(@"yoasobi\the book\01 Epilogue.flac", Target(Plan(RomajiNames.None, song), song));
    }

    [Fact]
    public void LongNames_AreShortened()
    {
        var song = Song(@"A\B\c.flac", "A", new string('x', 400), "T");
        string target = Target(Plan(RomajiNames.None, song), song);
        Assert.Equal(LibraryOrganizer.MaxNameLength, target.Split('\\')[1].Length);
    }

    [Theory]
    [InlineData("ヨルシカ", true)]
    [InlineData("필릭스", true)]
    [InlineData("fhána", false)]
    [InlineData("DIALOGUE+", false)]
    [InlineData("cosMo@暴走P", true)]
    [InlineData("ＡＢＣ", false)]
    public void NeedsRomaji_OnlyForNonLatinLetters(string name, bool expected) =>
        Assert.Equal(expected, LibraryOrganizer.NeedsRomaji(name));

    [Fact]
    public void RomajiFromMusicBrainz_PrefersTheEnglishAlias_ThenTheSortName()
    {
        var withAlias = new MbArtist("1", "ヨルシカ", "Yorushika",
            [new MbAlias("夜しか", "", "ja", false), new MbAlias("Yorushika", "Yorushika", "en", true)]);
        var sortOnly = new MbArtist("2", "米津玄師", "Yonezu, Kenshi", []);
        var latin = new MbArtist("3", "Aimer", "Aimer", [new MbAlias("エメ", "", "ja", false)]);

        Assert.Equal("Yorushika", ArtistRomajiFinder.Choose(withAlias));
        Assert.Equal("Kenshi Yonezu", ArtistRomajiFinder.Choose(sortOnly));
        Assert.Null(ArtistRomajiFinder.Choose(latin));
    }
}

/// <summary>Memindah file sungguhan dengan LibraryOrganizer.Apply, dengan database dan folder sementara.</summary>
public sealed class LibraryOrganizerApplyTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "MusicPlayer.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _library;
    private readonly string _journal;
    private readonly LibraryDatabase _database;

    public LibraryOrganizerApplyTests()
    {
        _library = Path.Combine(_root, "music", "Japan");
        Directory.CreateDirectory(_library);
        _journal = Path.Combine(_root, "organize.json");
        _database = new LibraryDatabase(Path.Combine(_root, "library.db"));
        _database.AddFolder(_library);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void MovedSong_TakesItsLyricsCoverHistoryFavouriteAndPlaylists_AndTheOldFolderIsRemoved()
    {
        string song = Add(@"米津玄師 & 宇多田ヒカル\JANE DOE\01 JANE DOE.flac");
        File.WriteAllText(Path.ChangeExtension(song, ".lrc"), "[00:01.00]a");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(song)!, "cover.jpg"), "jpg");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(song)!, "Thumbs.db"), "x");
        _database.RecordPlay(song, Now);
        _database.SetFavourite(song, true, Now);
        long playlist = _database.CreatePlaylist("Mix", Now);
        _database.AddToPlaylist(playlist, [song], Now);
        string target = Path.Combine(_library, "米津玄師 (Kenshi Yonezu)", "JANE DOE", "01 JANE DOE.flac");

        var result = Apply(new OrganizeMove(song, target, "米津玄師"));

        Assert.Equal([(song, target)], result.Moved);
        Assert.Empty(result.Failed);
        Assert.True(File.Exists(target));
        Assert.True(File.Exists(Path.ChangeExtension(target, ".lrc")));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(target)!, "cover.jpg")));
        Assert.False(Directory.Exists(Path.Combine(_library, "米津玄師 & 宇多田ヒカル")));
        Assert.True(Directory.Exists(_library));

        var track = Assert.Single(_database.GetTracks());
        Assert.Equal(target, track.FilePath);
        Assert.Equal(Path.GetDirectoryName(target), track.FolderPath);
        Assert.Equal(target, Assert.Single(_database.GetMostPlayed()).Track.FilePath);
        Assert.Equal([target], _database.GetFavouritePaths());
        Assert.Equal([target], _database.GetPlaylistPaths(playlist));
        Assert.Equal(target, _database.GetPathMoves()[song]);
        Assert.False(File.Exists(_journal));
    }

    [Fact]
    public void FileThatAppearedAtTheTarget_IsNeverOverwritten()
    {
        string song = Add(@"A\X\a.flac");
        string target = Path.Combine(_library, "A", "X", "01 a.flac");
        File.WriteAllText(target, "someone else's file");

        var result = Apply(new OrganizeMove(song, target, "A"));

        Assert.Empty(result.Moved);
        Assert.Single(result.Failed);
        Assert.Equal("someone else's file", File.ReadAllText(target));
        Assert.True(File.Exists(song));
        Assert.Equal(song, Assert.Single(_database.GetTracks()).FilePath);
    }

    [Fact]
    public void SongWaitingForAnotherToMoveAway_IsMovedAfterIt()
    {
        string first = Add(@"A\X\a.flac");
        string second = Add(@"A\X\01 One.flac", "second");
        string firstTarget = second, secondTarget = Path.Combine(_library, "A", "X", "02 Two.flac");

        // Urutan sengaja terbalik: a.flac menunggu 01 One.flac pindah dulu
        var result = Apply(new OrganizeMove(first, firstTarget, "A"), new OrganizeMove(second, secondTarget, "A"));

        Assert.Equal(2, result.Moved.Count);
        Assert.Equal("second", File.ReadAllText(secondTarget));
        Assert.Equal([firstTarget, secondTarget], _database.GetTracks().Select(t => t.FilePath).Order());
    }

    [Fact]
    public void CaseOnlyRename_Works()
    {
        string song = Add(@"A\X\01 one.flac");
        string target = Path.Combine(_library, "A", "X", "01 One.flac");

        var result = Apply(new OrganizeMove(song, target, "A"));

        Assert.Single(result.Moved);
        Assert.Equal("01 One.flac", Path.GetFileName(Directory.GetFiles(Path.GetDirectoryName(target)!).Single()));
        Assert.Equal(target, Assert.Single(_database.GetTracks()).FilePath);
    }

    [Fact]
    public void MovesOutsideTheLibraryFolder_AreRefused()
    {
        string song = Add(@"A\X\a.flac");
        string outside = Path.Combine(_root, "elsewhere", "a.flac");

        var result = Apply(new OrganizeMove(song, outside, "A"), new OrganizeMove(song + "x", song + ".mp3", "A"));

        Assert.Empty(result.Moved);
        Assert.Equal(2, result.Failed.Count);
        Assert.True(File.Exists(song));
        Assert.False(File.Exists(outside));
    }

    [Fact]
    public void Cancelled_StopsBeforeTheNextSong_AndKeepsWhatWasDone()
    {
        string a = Add(@"A\X\a.flac"), b = Add(@"A\X\b.flac", "b");
        using var cts = new CancellationTokenSource();
        var progress = new Sync<OrganizeProgress>(_ => cts.Cancel());

        var result = LibraryOrganizer.Apply(
            [new OrganizeMove(a, Path.Combine(_library, "A", "Y", "01 a.flac"), "A"), new OrganizeMove(b, Path.Combine(_library, "A", "Y", "02 b.flac"), "A")],
            _database.GetFolders(), _database, _journal, progress, cts.Token, () => Now);

        Assert.True(result.Cancelled);
        Assert.Single(result.Moved);
        Assert.True(File.Exists(b));
        Assert.False(File.Exists(_journal));
        Assert.Equal(2, _database.GetTracks().Count);
    }

    [Fact]
    public void InterruptedRun_IsFinishedByRecover()
    {
        string song = Add(@"A\X\a.flac");
        File.WriteAllText(Path.ChangeExtension(song, ".lrc"), "lyrics");
        string target = Path.Combine(_library, "A", "Y", "01 a.flac");
        string untouched = Add(@"A\X\b.flac", "b");
        File.WriteAllText(_journal, $$"""
            {"version":1,"moves":[
              {"source":{{System.Text.Json.JsonSerializer.Serialize(song)}},"target":{{System.Text.Json.JsonSerializer.Serialize(target)}}},
              {"source":{{System.Text.Json.JsonSerializer.Serialize(untouched)}},"target":{{System.Text.Json.JsonSerializer.Serialize(untouched + ".flac")}}}]}
            """);

        // Aplikasi tertutup setelah file pindah, sebelum database diperbarui (dan sebelum .lrc-nya ikut pindah)
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(song, target);

        Assert.Equal(1, LibraryOrganizer.Recover(_journal, _database, () => Now));

        Assert.Equal([untouched, target], _database.GetTracks().Select(t => t.FilePath).Order());
        Assert.True(File.Exists(Path.ChangeExtension(target, ".lrc")));
        Assert.False(File.Exists(_journal));
    }

    [Fact]
    public void MovingAgain_KeepsTheHistoryOneStep()
    {
        string a = Add(@"A\X\a.flac");
        string b = Path.Combine(_library, "A", "Y", "b.flac"), c = Path.Combine(_library, "A", "Z", "c.flac");

        Apply(new OrganizeMove(a, b, "A"));
        Apply(new OrganizeMove(b, c, "A"));

        var moves = _database.GetPathMoves();
        Assert.Equal(c, moves[a]);
        Assert.Equal(c, moves[b]);

        Apply(new OrganizeMove(c, a, "A"));
        moves = _database.GetPathMoves();
        Assert.False(moves.ContainsKey(a));
        Assert.Equal(a, moves[b]);
        Assert.Equal(a, moves[c]);
    }

    [Fact]
    public void RealTags_AreReadForTheMainArtist()
    {
        string song = Add(@"x\a.flac");
        using (var file = TagLib.File.Create(song))
        {
            var xiph = (TagLib.Ogg.XiphComment)file.GetTag(TagLib.TagTypes.Xiph, true);
            xiph.SetField("ALBUMARTIST", "米津玄師 & 宇多田ヒカル");
            xiph.SetField("ALBUMARTISTS", ["米津玄師", "宇多田ヒカル"]);
            xiph.SetField("MUSICBRAINZ_ALBUMARTISTID", ["09d4a85c", "b539e453"]);
            file.Save();
        }

        var track = LibraryOrganizer.WithArtistTags(new OrganizeTrack(song, _library));

        Assert.Equal(["米津玄師", "宇多田ヒカル"], track.AlbumArtists);
        Assert.Equal(["09d4a85c", "b539e453"], track.AlbumArtistIds);
    }

    [Fact]
    public void RomajiChoices_AreKept_AndMusicBrainzDoesNotReplaceTheUsersChoice()
    {
        _database.SaveUserRomaji("じん", "JIN");
        _database.SaveMusicBrainzRomaji("じん", "mbid", "Jin", Now);
        _database.SaveMusicBrainzRomaji("ヨルシカ", null, null, Now);

        var saved = _database.GetArtistRomaji().ToDictionary(r => r.Name);

        Assert.Equal(("JIN", "Jin", "mbid"), (saved["じん"].User, saved["じん"].MusicBrainz, saved["じん"].Mbid));
        Assert.Null(saved["ヨルシカ"].MusicBrainz);
        Assert.NotNull(saved["ヨルシカ"].FetchedUtc);
    }

    private OrganizeResult Apply(params OrganizeMove[] moves) =>
        LibraryOrganizer.Apply(moves, _database.GetFolders(), _database, _journal, null, CancellationToken.None, () => Now);

    /// <summary>Lagu di library (file dan barisnya di database).</summary>
    private string Add(string relative, string content = "audio")
    {
        string path = Path.Combine(_library, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (content == "audio")
            File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Tags", "silence.flac"), path);
        else
            File.WriteAllText(path, content);
        _database.UpsertTracks([new Track { FilePath = path, FolderPath = Path.GetDirectoryName(path)!, Codec = "FLAC" }]);
        return path;
    }

    private sealed class Sync<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
