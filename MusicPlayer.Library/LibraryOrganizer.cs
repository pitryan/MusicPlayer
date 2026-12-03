using System.Text;
using System.Text.RegularExpressions;

namespace MusicPlayer.Library;

/// <summary>
/// Satu lagu library untuk disusun ulang: path-nya sekarang, folder library-nya, dan tag yang menentukan tempatnya.
/// <see cref="AlbumArtists"/> dan <see cref="AlbumArtistIds"/> adalah tag ALBUMARTISTS dan MUSICBRAINZ_ALBUMARTISTID dari
/// Picard (satu nilai per artis, artis utama lebih dulu); kosong kalau file tidak menyimpannya.
/// </summary>
public sealed record OrganizeTrack(string FilePath, string LibraryFolder)
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? AlbumArtist { get; init; }
    public int? TrackNumber { get; init; }
    public int? DiscNumber { get; init; }
    public IReadOnlyList<string> AlbumArtists { get; init; } = [];
    public IReadOnlyList<string> AlbumArtistIds { get; init; } = [];

    public static OrganizeTrack From(Track track, string libraryFolder) => new(track.FilePath, libraryFolder)
    {
        Title = track.Title,
        Artist = track.Artist,
        Album = track.Album,
        AlbumArtist = track.AlbumArtist,
        TrackNumber = track.TrackNumber,
        DiscNumber = track.DiscNumber,
    };

    /// <summary>
    /// Lagu ini dengan tag yang akan ditulis (kunci field Picard, seperti hasil MusicBrainzTagger.BuildTags), untuk melihat
    /// tempat barunya sebelum tag-nya disimpan. Field yang tidak ada di <paramref name="tags"/> tetap; nilai kosong berarti
    /// tag itu dihapus. ALBUMARTISTS tetap dari file kalau tidak diberikan.
    /// </summary>
    public OrganizeTrack WithTags(IReadOnlyDictionary<string, string> tags)
    {
        string? Text(string key, string? current) =>
            tags.TryGetValue(key, out string? value) ? (string.IsNullOrWhiteSpace(value) ? null : value.Trim()) : current;
        int? Number(string key, int? current)
        {
            if (!tags.TryGetValue(key, out string? value))
                return current;
            string first = value.Split('/')[0].Trim();
            return int.TryParse(first, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n > 0 ? n : null;
        }
        IReadOnlyList<string> List(string key, IReadOnlyList<string> current) =>
            tags.TryGetValue(key, out string? value)
                ? value.Split(TagFields.Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : current;

        return this with
        {
            Title = Text("title", Title),
            Artist = Text("artist", Artist),
            Album = Text("album", Album),
            AlbumArtist = Text("albumartist", AlbumArtist),
            TrackNumber = Number("tracknumber", TrackNumber),
            DiscNumber = Number("discnumber", DiscNumber),
            AlbumArtists = List("albumartists", AlbumArtists),
            AlbumArtistIds = List("musicbrainz_albumartistid", AlbumArtistIds),
        };
    }
}

/// <summary>Asal romaji di nama folder artis.</summary>
public enum RomajiSource
{
    /// <summary>Tidak ada romaji: folder hanya memakai nama aslinya.</summary>
    None,

    /// <summary>Ditulis sendiri oleh pengguna (juga kalau sengaja dikosongkan).</summary>
    User,

    /// <summary>Dari nama folder artis sekarang, yang sudah berbentuk "nama (romaji)".</summary>
    Folder,

    /// <summary>Dari alias artis di MusicBrainz.</summary>
    MusicBrainz,

    /// <summary>Dari nama folder artis di perangkat yang tersambung (buatan pengguna).</summary>
    Device,
}

/// <summary>
/// Sumber romaji untuk <see cref="LibraryOrganizer.Plan"/>: <see cref="Overrides"/> dari pengguna (nilai kosong berarti
/// sengaja tanpa romaji), lalu nama folder sekarang, lalu <see cref="Lookup"/> (cache MusicBrainz; nama dan MBID artis).
/// </summary>
public sealed record RomajiNames(IReadOnlyDictionary<string, string> Overrides, Func<string, string?, string?> Lookup)
{
    public static RomajiNames None { get; } = new(new Dictionary<string, string>(), (_, _) => null);

    /// <summary>
    /// Romaji dari nama folder artis di perangkat yang tersambung (misalnya "ヨルシカ (Yorushika)" di Echo Mini), buatan
    /// pengguna sendiri; lihat <see cref="LibraryOrganizer.RomajiFromFolderNames"/>. Dipakai sebelum MusicBrainz.
    /// </summary>
    public IReadOnlyDictionary<string, string> FromDevice { get; init; } = new Dictionary<string, string>();
}

/// <summary>Artis utama di rencana, untuk daftar romaji yang bisa diedit.</summary>
public sealed record OrganizeArtist(string Name, string? MusicBrainzId, string? Romaji, RomajiSource Source, string Folder, int Songs)
{
    /// <summary>Nama ini mengandung huruf selain huruf Latin, jadi folder-nya diberi romaji kalau ada.</summary>
    public bool NeedsRomaji => LibraryOrganizer.NeedsRomaji(Name);
}

/// <summary>Alasan sebuah lagu tidak dipindah.</summary>
public enum OrganizeProblem
{
    /// <summary>Tag artis, album, atau judulnya kosong.</summary>
    MissingTags,

    /// <summary>Lagu lain di rencana ini mendapat nama yang sama.</summary>
    SameTarget,

    /// <summary>Tempat barunya sudah berisi file lain (tidak pernah ditimpa).</summary>
    TargetExists,

    /// <summary>File .lrc di tempat barunya sudah ada (milik file lain).</summary>
    LyricsExist,

    /// <summary>Path barunya terlalu panjang untuk Windows.</summary>
    PathTooLong,
}

/// <summary>Satu lagu yang dipindah atau diganti namanya. <paramref name="Artist"/> adalah nama artis utamanya.</summary>
public sealed record OrganizeMove(string Source, string Target, string Artist);

/// <summary>Satu lagu yang dilewati, dengan tempat yang seharusnya (null kalau tidak bisa ditentukan).</summary>
public sealed record OrganizeSkip(string Source, string? Target, OrganizeProblem Problem, string Artist);

/// <summary>Rencana menyusun ulang: yang dipindah, yang dilewati, berapa yang sudah di tempatnya, dan artis-artisnya.</summary>
public sealed record OrganizePlan(
    IReadOnlyList<OrganizeMove> Moves,
    IReadOnlyList<OrganizeSkip> Skipped,
    int Unchanged,
    IReadOnlyList<OrganizeArtist> Artists);

/// <summary>
/// Menyusun nama folder dan file library dari tag: folder library\artis utama\album\nomor judul.ext. Artis utama adalah album
/// artist pertama (kolaborasi masuk ke folder artis utamanya), ditulis dengan romaji dalam kurung kalau namanya bukan huruf
/// Latin ("ヨルシカ (Yorushika)"). Nama file tanpa artis dan tanpa "feat."; album dengan beberapa disc memakai "1-01".
/// Karakter yang tidak boleh dipakai Windows diganti dengan huruf lebarnya ("／", "？"). Tag tidak pernah diubah.
/// </summary>
public static partial class LibraryOrganizer
{
    /// <summary>Panjang maksimum satu nama folder atau file (FAT32 dan exFAT di pemutar portabel membatasi 255).</summary>
    public const int MaxNameLength = 150;

    /// <summary>Panjang maksimum path lengkap, sedikit di bawah MAX_PATH supaya aplikasi lain juga bisa membukanya.</summary>
    public const int MaxPathLength = 250;

    private static readonly Dictionary<char, char> FullWidth = new()
    {
        ['\\'] = '＼', ['/'] = '／', [':'] = '：', ['*'] = '＊', ['?'] = '？', ['"'] = '＂', ['<'] = '＜', ['>'] = '＞', ['|'] = '｜',
    };

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    // "(feat. GUMI)", "[ft. X]", "（feat. X）" di judul, dan " feat. X" di akhir judul
    [GeneratedRegex(@"\s*[\(\[（［]\s*(feat\.?|ft\.?|featuring)\s[^\)\]）］]*[\)\]）］]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeaturingInBrackets();

    // Hanya dengan titik: "Music Featuring Love" adalah judul, bukan artis tamu
    [GeneratedRegex(@"\s+(feat\.|ft\.)\s.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeaturingAtEnd();

    // Pemisah kredit yang pasti berarti artis tamu
    [GeneratedRegex(@"\s+(feat\.?|ft\.|featuring)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeaturingSeparator();

    // Pemisah yang juga bisa bagian dari nama grup ("MYTH & ROID"): hanya dipakai kalau bagian pertamanya artis yang dikenal
    [GeneratedRegex(@"\s*[×✕]\s*|\s+(&|x|X|and|with|vs\.?)\s+|\s*[,、/／]\s*", RegexOptions.CultureInvariant)]
    private static partial Regex CollaborationSeparator();

    // Folder artis yang sudah berbentuk "nama (romaji)"
    [GeneratedRegex(@"^(?<name>.+) \((?<romaji>[^()]+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex NameWithRomaji();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// Menyusun rencana untuk lagu-lagu di <paramref name="scope"/> (semua lagu kalau null). <paramref name="tracks"/> sebaiknya
    /// seluruh library: dipakai untuk mengenali nama artis di kredit kolaborasi dan album dengan beberapa disc.
    /// <paramref name="fileExists"/> menggantikan File.Exists (untuk tes).
    /// </summary>
    public static OrganizePlan Plan(IReadOnlyList<OrganizeTrack> tracks, RomajiNames romaji,
        Func<OrganizeTrack, bool>? scope = null, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        var known = new HashSet<string>(
            tracks.Select(t => t.AlbumArtist).Concat(tracks.SelectMany(t => t.AlbumArtists)).OfType<string>().Select(n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);

        // Artis utama setiap lagu, lalu romaji per nama artis (dari pengguna, nama folder sekarang, atau MusicBrainz)
        var primaries = tracks.Select(t => PrimaryArtist(t, known)).ToList();
        var artists = new Dictionary<string, (string Name, string? Id, string? Romaji, RomajiSource Source)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < tracks.Count; i++)
        {
            if (primaries[i] is not { } primary)
                continue;
            if (artists.TryGetValue(primary.Name, out var existing))
            {
                if (existing.Id is null && primary.Id is not null)
                    artists[primary.Name] = existing with { Id = primary.Id };
                continue;
            }
            artists[primary.Name] = (primary.Name, primary.Id, null, RomajiSource.None);
        }
        foreach (string name in artists.Keys.ToList())
        {
            var artist = artists[name];
            var (value, source) = FindRomaji(artist.Name, artist.Id, romaji, tracks, primaries);
            artists[name] = artist with { Romaji = value, Source = source };
        }

        // Tempat baru setiap lagu
        var targets = new string?[tracks.Count];
        var problems = new OrganizeProblem?[tracks.Count];
        var folders = new string[tracks.Count];
        var albumFolders = new string[tracks.Count];
        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            if (primaries[i] is not { } primary || string.IsNullOrWhiteSpace(track.Album) || string.IsNullOrWhiteSpace(track.Title))
            {
                problems[i] = OrganizeProblem.MissingTags;
                continue;
            }
            var artist = artists[primary.Name];
            albumFolders[i] = ArtistFolder(artist.Name, artist.Romaji);
            folders[i] = ChosenArtistFolder(track, artist.Name) ?? albumFolders[i];
        }

        // Album dengan lebih dari satu disc (di seluruh library, bukan hanya di scope): nomor file diberi nomor disc
        var discs = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < tracks.Count; i++)
        {
            if (problems[i] is not null)
                continue;
            string key = AlbumKey(tracks[i], albumFolders[i]);
            if (!discs.TryGetValue(key, out var set))
                discs[key] = set = [];
            set.Add(tracks[i].DiscNumber is > 0 and var disc ? disc : 1);
        }

        for (int i = 0; i < tracks.Count; i++)
        {
            if (problems[i] is not null)
                continue;
            var track = tracks[i];
            bool multiDisc = discs[AlbumKey(track, albumFolders[i])].Count > 1;
            string library = LibraryPaths.NormalizeFolder(track.LibraryFolder);
            string target = Path.Combine(library, folders[i], FolderName(track.Album!), FileName(track, multiDisc));
            targets[i] = KeepFolderCase(track.FilePath, target);
            if (targets[i]!.Length > MaxPathLength)
                problems[i] = OrganizeProblem.PathTooLong;
        }

        var inScope = Enumerable.Range(0, tracks.Count).Where(i => scope is null || scope(tracks[i])).ToList();
        int unchanged = 0;
        var moving = new List<int>();
        foreach (int i in inScope)
        {
            if (problems[i] is null && string.Equals(targets[i], tracks[i].FilePath, StringComparison.Ordinal))
                unchanged++;
            else if (problems[i] is null)
                moving.Add(i);
        }

        // Dua lagu dengan tujuan yang sama, atau dengan nama yang sama tanpa ekstensi ("01 A.flac" dan "01 A.mp3", yang akan
        // berbagi satu .lrc) dan salah satunya punya .lrc: keduanya dilewati
        var sameTarget = moving.GroupBy(i => targets[i]!, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g);
        // Termasuk lagu yang tidak pindah (di luar cakupan, atau sudah di tempatnya): tempat akhir setiap lagu dibandingkan
        var movingSet = moving.ToHashSet();
        string FinalPath(int i) => movingSet.Contains(i) ? targets[i]! : tracks[i].FilePath;
        var sameLyrics = Enumerable.Range(0, tracks.Count)
            .GroupBy(i => LyricsFor(FinalPath(i)), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1 && g.Any(movingSet.Contains) && g.Any(i => fileExists(LyricsFor(tracks[i].FilePath))))
            .SelectMany(g => g.Where(movingSet.Contains));
        foreach (int i in sameTarget.Concat(sameLyrics).ToList())
            problems[i] = OrganizeProblem.SameTarget;

        // Tempat yang sudah berisi file: boleh hanya kalau file itu sendiri pindah (nama yang hanya berbeda huruf besar-kecilnya),
        // atau file itu lagu lain yang ikut pindah di rencana ini. Diulang sampai tetap, karena lagu yang dilewati tidak pindah.
        var leaving = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (int i in moving)
            leaving[tracks[i].FilePath] = i;
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (int i in moving)
            {
                if (problems[i] is not null)
                    continue;
                string target = targets[i]!;
                if (fileExists(target) && !Frees(target, i))
                {
                    problems[i] = OrganizeProblem.TargetExists;
                    changed = true;
                    continue;
                }

                // .lrc yang sudah ada di tempat baru milik file lain: lagu ini tidak boleh "mengambil" liriknya, dan liriknya
                // sendiri tidak boleh menimpanya
                string targetLyrics = LyricsFor(target);
                if (fileExists(targetLyrics) && !FreesLyrics(targetLyrics, i))
                {
                    problems[i] = OrganizeProblem.LyricsExist;
                    changed = true;
                }
            }
        }

        var moves = new List<OrganizeMove>();
        var skipped = new List<OrganizeSkip>();
        foreach (int i in inScope)
        {
            string artist = primaries[i]?.Name ?? "";
            if (problems[i] is { } problem)
                skipped.Add(new OrganizeSkip(tracks[i].FilePath, targets[i], problem, artist));
            else if (!string.Equals(targets[i], tracks[i].FilePath, StringComparison.Ordinal))
                moves.Add(new OrganizeMove(tracks[i].FilePath, targets[i]!, artist));
        }

        var songs = inScope.Where(i => primaries[i] is not null)
            .GroupBy(i => primaries[i]!.Value.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var artistList = artists.Values
            .Where(a => songs.ContainsKey(a.Name))
            .Select(a => new OrganizeArtist(a.Name, a.Id, a.Romaji, a.Source, ArtistFolder(a.Name, a.Romaji), songs[a.Name]))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new OrganizePlan(moves, skipped, unchanged, artistList);

        // Path ini sekarang dipakai lagu yang ikut pindah (dan tidak dilewati), atau oleh lagu ini sendiri
        bool Frees(string path, int self)
        {
            if (string.Equals(path, tracks[self].FilePath, StringComparison.OrdinalIgnoreCase))
                return true;
            return leaving.TryGetValue(path, out int other) && other != self && problems[other] is null;
        }

        bool FreesLyrics(string lyrics, int self)
        {
            if (string.Equals(lyrics, LyricsFor(tracks[self].FilePath), StringComparison.OrdinalIgnoreCase))
                return true;
            return moving.Any(j => j != self && problems[j] is null
                                   && string.Equals(LyricsFor(tracks[j].FilePath), lyrics, StringComparison.OrdinalIgnoreCase));
        }
    }

    internal static string LyricsFor(string audioPath) => Path.ChangeExtension(audioPath, ".lrc");

    private static string AlbumKey(OrganizeTrack track, string artistFolder) =>
        LibraryPaths.NormalizeFolder(track.LibraryFolder) + "\n" + artistFolder + "\n" + FolderName(track.Album!);

    /// <summary>
    /// Folder yang namanya hanya berbeda huruf besar-kecilnya tidak diganti (Windows menganggapnya folder yang sama, dan
    /// mengganti nama folder ikut memindah file lain di dalamnya). Nama file tetap boleh berganti huruf besar-kecilnya.
    /// </summary>
    private static string KeepFolderCase(string current, string target)
    {
        string currentFolder = Path.GetDirectoryName(current) ?? "";
        string targetFolder = Path.GetDirectoryName(target) ?? "";
        return string.Equals(currentFolder, targetFolder, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(currentFolder, Path.GetFileName(target))
            : target;
    }

    /// <summary>
    /// Artis utama lagu ini: nilai pertama ALBUMARTISTS (dengan MBID pertamanya), kalau masih sesuai dengan album artist-nya.
    /// Tanpa itu, album artist (atau artis) dipisah di "feat."; pemisah lain ("&amp;", "×", ",") hanya dipakai kalau bagian
    /// pertamanya juga dikenal sebagai artis di library, supaya nama grup seperti "MYTH &amp; ROID" tetap utuh.
    /// </summary>
    internal static (string Name, string? Id)? PrimaryArtist(OrganizeTrack track, IReadOnlySet<string> known)
    {
        string credit = (string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.Artist : track.AlbumArtist)?.Trim() ?? "";
        if (track.AlbumArtists.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))?.Trim() is { } first
            && (credit.Length == 0 || Contains(credit, first)))
        {
            string? id = track.AlbumArtistIds.Count == track.AlbumArtists.Count ? track.AlbumArtistIds[0].Trim() : null;
            return (first, string.IsNullOrEmpty(id) ? null : id);
        }
        if (credit.Length == 0)
            return null;

        string name = FeaturingSeparator().Split(credit)[0].Trim();
        string[] parts = CollaborationSeparator().Split(name);
        if (parts.Length > 1 && parts[0].Trim() is { Length: > 0 } lead && known.Contains(lead))
            name = lead;
        return name.Length > 0 ? (name, null) : null;
    }

    private static bool Contains(string credit, string name) =>
        DeviceCopy.Normalize(credit).Contains(DeviceCopy.Normalize(name), StringComparison.Ordinal);

    private static (string? Romaji, RomajiSource Source) FindRomaji(string name, string? id, RomajiNames romaji,
        IReadOnlyList<OrganizeTrack> tracks, IReadOnlyList<(string Name, string? Id)?> primaries)
    {
        if (romaji.Overrides.TryGetValue(name, out string? chosen))
            return Usable(name, chosen) is { } value ? (value, RomajiSource.User) : (null, RomajiSource.User);
        if (!NeedsRomaji(name))
            return (null, RomajiSource.None);

        // Folder artis sekarang yang sudah berbentuk "nama (romaji)", misalnya buatan pengguna sendiri: romaji-nya dipakai
        string folderName = FolderName(name);
        for (int i = 0; i < tracks.Count; i++)
        {
            if (primaries[i] is not { } primary || !string.Equals(primary.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            // Spasi diabaikan: "水野あつ  (Atsu Mizuno)" dan "原口 沙輔 (…)" untuk "水野あつ" dan "原口沙輔"
            if (CurrentArtistFolder(tracks[i]) is { } current && NameWithRomaji().Match(current) is { Success: true } match
                && string.Equals(WithoutSpaces(match.Groups["name"].Value), WithoutSpaces(folderName), StringComparison.OrdinalIgnoreCase)
                && Usable(name, match.Groups["romaji"].Value) is { } fromFolder)
                return (fromFolder, RomajiSource.Folder);
        }

        if (romaji.FromDevice.TryGetValue(RomajiKey(name), out string? onDevice) && Usable(name, onDevice) is { } fromDevice)
            return (fromDevice, RomajiSource.Device);

        return Usable(name, romaji.Lookup(name, id)) is { } found ? (found, RomajiSource.MusicBrainz) : (null, RomajiSource.None);
    }

    /// <summary>
    /// Folder artis yang dipilih pengguna sendiri, yang tetap dipakai: folder bernama satu artis yang ikut dikreditkan di lagu
    /// atau albumnya, tapi bukan artis utama album itu. Misalnya lagu kemu di kompilasi "IA SUPER BEST" (album artist IA)
    /// di folder "kemu", "DECO*27×堀江晶太(kemu)" di "kemu", atau "Giga &amp; Mitchie M" di "Mitchie M". Album dan nama file-nya
    /// tetap dirapikan, dan tag tidak diubah (di library albumnya tetap satu album). Folder yang namanya kredit lengkap
    /// ("LiSA feat. 필릭스") atau artis utamanya sendiri mengikuti aturan biasa. Null: folder artis mengikuti album artist.
    /// </summary>
    private static string? ChosenArtistFolder(OrganizeTrack track, string primary)
    {
        if (CurrentArtistFolder(track) is not { } current)
            return null;
        string name = NameWithRomaji().Match(current) is { Success: true } match ? match.Groups["name"].Value : current;
        string folderArtist = DeviceCopy.Normalize(name);
        string albumCredit = DeviceCopy.Normalize(string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.Artist : track.AlbumArtist);
        if (folderArtist.Length == 0 || folderArtist == DeviceCopy.Normalize(primary)
            || folderArtist == albumCredit || DeviceCopy.Normalize(current) == albumCredit)
            return null;

        var credits = new[] { albumCredit, DeviceCopy.Normalize(track.Artist) };
        bool credited = credits.Any(c => c.Contains(folderArtist, StringComparison.Ordinal))
                        || track.AlbumArtists.Any(a => DeviceCopy.Normalize(a) == folderArtist);
        return credited ? current : null;
    }

    /// <summary>Folder pertama di bawah folder library ("Japan\ヨルシカ\…" → "ヨルシカ"), null kalau lagunya langsung di sana.</summary>
    private static string? CurrentArtistFolder(OrganizeTrack track)
    {
        string library = LibraryPaths.NormalizeFolder(track.LibraryFolder);
        if (!LibraryPaths.IsUnder(track.FilePath, library))
            return null;
        string[] parts = track.FilePath[library.Length..].Split(Path.DirectorySeparatorChar);
        return parts.Length > 1 ? parts[0] : null;
    }

    // Romaji yang bisa dipakai: tidak kosong, huruf Latin, dan belum tertulis di nama itu sendiri ("TOKOTOKO (西沢さんP)")
    private static string? Usable(string name, string? romaji)
    {
        string text = Whitespace().Replace(romaji ?? "", " ").Trim();
        if (text.Length == 0 || NeedsRomaji(text) || name.Contains(text, StringComparison.OrdinalIgnoreCase))
            return null;
        return text;
    }

    private static string WithoutSpaces(string text) => Whitespace().Replace(text, "");

    // Nama artis untuk mencocokkan nama folder: tanpa spasi (termasuk spasi lebar), huruf besar-kecil diabaikan
    private static string RomajiKey(string name) => WithoutSpaces(name).ToUpperInvariant();

    /// <summary>
    /// Romaji dari nama folder yang berbentuk "nama (romaji)", misalnya folder artis di pemutar portabel yang dulu diberi
    /// nama sendiri: "ヨルシカ (Yorushika)" → ヨルシカ = Yorushika. Nama yang muncul dengan dua romaji berbeda tidak dipakai.
    /// Kuncinya nama artis tanpa spasi dan tanpa membedakan huruf besar-kecil.
    /// </summary>
    public static IReadOnlyDictionary<string, string> RomajiFromFolderNames(IEnumerable<string> folderNames)
    {
        var found = new Dictionary<string, string?>();
        foreach (string folder in folderNames)
        {
            if (NameWithRomaji().Match(folder.Trim()) is not { Success: true } match)
                continue;
            string name = match.Groups["name"].Value.Trim();
            if (!NeedsRomaji(name) || Usable(name, match.Groups["romaji"].Value) is not { } romaji)
                continue;
            string key = RomajiKey(name);
            if (found.TryGetValue(key, out string? existing) && !string.Equals(existing, romaji, StringComparison.OrdinalIgnoreCase))
                found[key] = null; // dua romaji berbeda untuk satu nama: tidak ditebak
            else
                found.TryAdd(key, romaji);
        }
        return found.Where(f => f.Value is not null).ToDictionary(f => f.Key, f => f.Value!);
    }

    /// <summary>Nama folder artis: "ヨルシカ (Yorushika)", atau namanya saja kalau tidak ada romaji.</summary>
    public static string ArtistFolder(string name, string? romaji)
    {
        string folder = FolderName(name);
        if (Usable(name, romaji) is not { } value)
            return folder;
        return FolderName($"{name.Trim()} ({value})");
    }

    /// <summary>True kalau nama ini mengandung huruf selain huruf Latin (kana, kanji, hangul, Kiril, dan sebagainya).</summary>
    public static bool NeedsRomaji(string name)
    {
        foreach (var rune in name.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) && !IsLatin(rune.Value))
                return true;
        }
        return false;
    }

    private static bool IsLatin(int c) =>
        c <= 0x024F                      // Basic Latin sampai Latin Extended-B
        || c is >= 0x1E00 and <= 0x1EFF  // Latin Extended Additional
        || c is >= 0xFF21 and <= 0xFF3A  // huruf Latin lebar
        || c is >= 0xFF41 and <= 0xFF5A;

    /// <summary>Nama file: "01 Judul.flac", "1-01 Judul.flac" untuk album dengan beberapa disc, tanpa "(feat. …)".</summary>
    internal static string FileName(OrganizeTrack track, bool multiDisc)
    {
        string title = track.Title!.Trim();
        string withoutGuests = FeaturingAtEnd().Replace(FeaturingInBrackets().Replace(title, ""), "").Trim();
        if (withoutGuests.Length > 0)
            title = withoutGuests;

        string number = track.TrackNumber is > 0 and var n
            ? (multiDisc ? $"{(track.DiscNumber is > 0 and var d ? d : 1)}-{n:00} " : $"{n:00} ")
            : "";
        string extension = Path.GetExtension(track.FilePath);
        return Clean(number + title, MaxNameLength - extension.Length, folder: false) + extension;
    }

    /// <summary>Nama folder yang aman untuk Windows dan pemutar portabel.</summary>
    public static string FolderName(string text) => Clean(text, MaxNameLength, folder: true);

    /// <summary>
    /// Karakter yang tidak boleh dipakai Windows diganti huruf lebarnya, karakter kontrol dibuang, spasi dirapikan, dan
    /// nama dipotong ke <paramref name="maxLength"/>. Titik di akhir nama folder (dibuang Windows) menjadi "．", dan nama
    /// perangkat seperti "CON" diberi "_".
    /// </summary>
    private static string Clean(string text, int maxLength, bool folder)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsControl(c))
                builder.Append(' ');
            else
                builder.Append(FullWidth.TryGetValue(c, out char wide) ? wide : c);
        }
        string name = Whitespace().Replace(builder.ToString(), " ").Trim();

        if (name.Length > maxLength)
        {
            var elements = System.Globalization.StringInfo.GetTextElementEnumerator(name);
            var cut = new StringBuilder();
            while (elements.MoveNext() && cut.Length + elements.GetTextElement().Length <= maxLength)
                cut.Append(elements.GetTextElement());
            name = cut.ToString().TrimEnd();
        }

        if (folder)
        {
            int dots = name.Length - name.TrimEnd('.').Length;
            if (dots > 0)
                name = name[..^dots] + new string('．', dots);
        }
        if (name.Length == 0)
            name = "_";
        string stem = name.Split('.')[0].TrimEnd();
        if (ReservedNames.Contains(stem))
            name = stem + "_" + name[stem.Length..];
        return name;
    }
}
