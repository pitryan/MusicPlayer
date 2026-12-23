using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MusicPlayer.Library;

/// <summary>Data satu file yang dipakai untuk mencocokkannya dengan lagu di rilis MusicBrainz.</summary>
public sealed record MatchFile(string Path, int? Disc, int? Track, string Title, TimeSpan Duration)
{
    /// <summary>ISRC dari tag file (kode unik rekaman), kalau ada. Bisa beberapa, dipisah ";" atau ",".</summary>
    public string? Isrc { get; init; }
}

/// <summary>Hasil pencocokan satu file. <see cref="Track"/> null kalau tidak ada lagu yang cukup cocok.</summary>
public sealed record TrackMatch(string Path, MbMedium? Medium, MbTrack? Track, int Score);

/// <summary>
/// Mengubah rilis MusicBrainz menjadi tag, dengan nama dan aturan yang sama seperti MusicBrainz Picard, dan mencocokkan
/// file-file album dengan lagu-lagu di rilis itu.
/// </summary>
public static class MusicBrainzTagger
{
    /// <summary>ID MusicBrainz untuk "Various Artists": rilis seperti ini ditandai compilation, seperti di Picard.</summary>
    public const string VariousArtistsId = "89ad4ac3-39f7-470e-963a-56509c546377";

    // Pencocokan diterima mulai skor ini: misalnya nomor track cocok, atau judul sama persis
    private const int MinimumScore = 40;

    /// <summary>
    /// Field yang khusus milik satu rilis. Kalau rilis yang dipilih tidak memilikinya, field ini dikosongkan, supaya
    /// tidak tersisa data dari rilis lain (misalnya barcode atau ID MusicBrainz yang lama).
    /// </summary>
    private static readonly string[] ReleaseSpecificKeys =
    [
        "artists", "albumartists", "artistsort", "albumartistsort", "originaldate", "discsubtitle", "media", "releasestatus", "releasetype",
        "releasecountry", "label", "catalognumber", "barcode", "asin", "script", "language", "isrc",
        "musicbrainz_recordingid", "musicbrainz_trackid", "musicbrainz_albumid", "musicbrainz_releasegroupid",
        "musicbrainz_artistid", "musicbrainz_albumartistid", "musicbrainz_workid",
    ];

    /// <summary>
    /// Jenis relasi artis MusicBrainz dan field tag-nya, sama seperti Picard (mbjson.py). Relasi lain (mastering, recording,
    /// instrument, vocal, chorus master, design, ...) tidak ditulis: Picard menyimpannya sebagai performer, yang tidak ada di
    /// aplikasi ini.
    /// </summary>
    private static readonly Dictionary<string, string> CreditFields = new(StringComparer.Ordinal)
    {
        ["composer"] = "composer",
        ["lyricist"] = "lyricist",
        ["librettist"] = "lyricist",
        ["writer"] = "writer",
        ["arranger"] = "arranger",
        ["instrument arranger"] = "arranger",
        ["vocal arranger"] = "arranger",
        ["orchestrator"] = "arranger",
        ["producer"] = "producer",
        ["engineer"] = "engineer",
        ["audio"] = "engineer",
        ["sound"] = "engineer",
        ["live sound"] = "engineer",
        ["mix"] = "mixer",
        ["mix-DJ"] = "djmixer",
        ["remixer"] = "remixer",
        ["conductor"] = "conductor",
    };

    // Seperti bawaan Picard: paling banyak 5 genre, masing-masing dengan suara minimal 90% dari genre teratas
    private const int MaxGenres = 5;
    private const int MinGenreUsagePercent = 90;

    /// <summary>
    /// Mencocokkan setiap file dengan paling banyak satu lagu, dan setiap lagu dengan paling banyak satu file. Petunjuknya:
    /// ISRC, nomor disc dan track, durasi, dan judul. Pasangan dengan skor tertinggi dipilih lebih dulu. Satu file yang
    /// dicocokkan dengan rilis berisi satu lagu (single) diterima selama durasinya tidak jauh berbeda: pengguna sendiri yang
    /// memilih rilis itu, sedangkan nomor track (misalnya 9 dari album) dan judulnya (misalnya romaji) bisa saja berbeda.
    /// </summary>
    public static IReadOnlyList<TrackMatch> Match(IReadOnlyList<MatchFile> files, MbRelease release)
    {
        bool single = files.Count == 1 && release.Media.Sum(m => m.Tracks.Count) == 1;
        var candidates = new List<(int File, MbMedium Medium, MbTrack Track, int Score, double DurationGap)>();
        for (int i = 0; i < files.Count; i++)
        {
            foreach (var medium in release.Media)
            {
                foreach (var track in medium.Tracks)
                {
                    int score = Score(files[i], medium, track, out double gap);
                    if (score >= MinimumScore || (single && score >= 0))
                        candidates.Add((i, medium, track, score, gap));
                }
            }
        }

        var result = new TrackMatch?[files.Count];
        var usedTracks = new HashSet<MbTrack>();
        foreach (var c in candidates.OrderByDescending(c => c.Score).ThenBy(c => c.DurationGap))
        {
            if (result[c.File] is not null || !usedTracks.Add(c.Track))
                continue;
            result[c.File] = new TrackMatch(files[c.File].Path, c.Medium, c.Track, c.Score);
        }

        return files.Select((f, i) => result[i] ?? new TrackMatch(f.Path, null, null, 0)).ToList();
    }

    private static int Score(MatchFile file, MbMedium medium, MbTrack track, out double durationGap)
    {
        int score = 0;

        // ISRC sama: rekaman yang sama, apa pun judul dan nomor track-nya
        if (file.Isrc is { Length: > 0 } isrc && track.Isrcs.Count > 0
            && isrc.Split([';', ',', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(code => track.Isrcs.Contains(code, StringComparer.OrdinalIgnoreCase)))
            score += 60;

        if (file.Track is { } number && number == track.Position && (file.Disc ?? 1) == medium.Position)
            score += 40;

        durationGap = double.MaxValue;
        if (track.LengthMs is { } length && file.Duration > TimeSpan.Zero)
        {
            durationGap = Math.Abs(file.Duration.TotalSeconds - length / 1000.0);
            score += durationGap switch
            {
                <= 2 => 30,
                <= 5 => 15,
                > 15 => -20, // durasi jauh berbeda: hampir pasti lagu lain (atau versi lain)
                _ => 0,
            };
        }

        string fileTitle = NormalizeTitle(file.Title), trackTitle = NormalizeTitle(track.Title);
        if (fileTitle.Length > 0 && fileTitle == trackTitle)
            score += 40;
        else if (fileTitle.Length >= 3 && trackTitle.Length >= 3 && (fileTitle.Contains(trackTitle) || trackTitle.Contains(fileTitle)))
            score += 20;

        return score;
    }

    private static readonly Regex FeaturingPart = new(
        @"[\(\[（]\s*(feat\.?|ft\.?|featuring)\s[^\)\]）]*[\)\]）]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Judul untuk dibandingkan: huruf kecil, tanpa "(feat. …)", tanpa spasi dan tanda baca.</summary>
    public static string NormalizeTitle(string title)
    {
        string text = FeaturingPart.Replace(title, "").Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
                builder.Append(c);
        }
        return builder.ToString();
    }

    /// <summary>
    /// Tag untuk satu lagu dari rilis ini, dengan kunci field Picard (lihat TagFields). Field milik rilis yang tidak
    /// tersedia diberi nilai kosong (dihapus saat disimpan); tanggal yang tidak tersedia dibiarkan apa adanya. Credits
    /// (composer, lyricist, producer, ...) dan genre hanya ditulis kalau MusicBrainz memilikinya, supaya yang sudah ada
    /// di file tidak hilang.
    /// </summary>
    /// <param name="preferEnglishNames">Pakai alias bahasa Inggris artis kalau ada (misalnya "Nightcord at 25:00"
    /// untuk "25時、ナイトコードで。"), seperti opsi "Translate artist names" di Picard.</param>
    /// <param name="includeGenres">Tulis genre dari MusicBrainz (opsi "Use genres from MusicBrainz" di Picard).</param>
    public static Dictionary<string, string> BuildTags(MbRelease release, MbMedium medium, MbTrack track, bool preferEnglishNames,
        bool includeGenres = true)
    {
        var tags = ReleaseSpecificKeys.ToDictionary(k => k, _ => "");
        var trackCredits = track.Credits.Count > 0 ? track.Credits : release.Credits;

        tags["title"] = track.Title;
        tags["artist"] = CreditText(trackCredits, preferEnglishNames, sort: false);
        tags["artistsort"] = CreditText(trackCredits, preferEnglishNames, sort: true);
        tags["artists"] = Join(trackCredits.Select(c => Name(c, preferEnglishNames, sort: false)));
        tags["musicbrainz_artistid"] = Join(trackCredits.Select(c => c.Artist.Id));

        tags["album"] = release.Title;
        tags["albumartist"] = CreditText(release.Credits, preferEnglishNames, sort: false);
        tags["albumartists"] = Join(release.Credits.Select(c => Name(c, preferEnglishNames, sort: false)));
        tags["albumartistsort"] = CreditText(release.Credits, preferEnglishNames, sort: true);
        tags["musicbrainz_albumartistid"] = Join(release.Credits.Select(c => c.Artist.Id));

        if (release.Date is { } date)
            tags["date"] = date;
        tags["originaldate"] = release.FirstReleaseDate ?? "";

        // Seperti Picard: nomor track adalah urutannya di disc (bukan label seperti "A1" di piringan hitam)
        tags["tracknumber"] = track.Position.ToString(CultureInfo.InvariantCulture);
        tags["totaltracks"] = medium.TrackCount.ToString(CultureInfo.InvariantCulture);
        tags["discnumber"] = medium.Position.ToString(CultureInfo.InvariantCulture);
        tags["totaldiscs"] = release.Media.Count.ToString(CultureInfo.InvariantCulture);
        tags["discsubtitle"] = medium.Title ?? "";
        tags["media"] = medium.Format ?? "";

        tags["releasestatus"] = release.Status?.ToLowerInvariant() ?? "";
        tags["releasetype"] = Join(new[] { release.PrimaryType }.Concat(release.SecondaryTypes)
            .Where(t => !string.IsNullOrEmpty(t)).Select(t => t!.ToLowerInvariant()));
        tags["releasecountry"] = release.Country ?? "";
        tags["label"] = Join(release.Labels.Select(l => l.Name).OfType<string>().Distinct());
        tags["catalognumber"] = Join(release.Labels.Select(l => l.CatalogNumber).OfType<string>().Distinct());
        tags["barcode"] = release.Barcode ?? "";
        tags["asin"] = release.Asin ?? "";
        tags["script"] = release.Script ?? "";
        tags["language"] = release.Language ?? "";
        tags["isrc"] = Join(track.Isrcs);

        tags["musicbrainz_albumid"] = release.Id;
        tags["musicbrainz_releasegroupid"] = release.ReleaseGroupId ?? "";
        tags["musicbrainz_trackid"] = track.Id;
        tags["musicbrainz_recordingid"] = track.RecordingId;

        if (release.Credits.Any(c => c.Artist.Id == VariousArtistsId))
            tags["compilation"] = "1";

        // MusicBrainz tidak mengirim relasi rekaman ini (rilis yang sangat besar): credits dan ID work yang sudah ada di file
        // dibiarkan, karena relasi rilis saja akan memotong daftar yang lebih lengkap
        if (track.RelationsMissing)
        {
            tags.Remove("musicbrainz_workid");
        }
        else
        {
            // Credits dari relasi rilis (berlaku untuk semua lagu), rekaman, lalu work-nya, seperti Picard
            var known = KnownArtists(release);
            // Versi instrumental sebuah work tidak mendapat penulis liriknya (seperti Picard)
            var relations = release.Relations.Where(r => AppliesTo(r, medium)).Concat(track.Relations).Concat(track.Works.SelectMany(w => w.Instrumental
                ? w.Relations.Where(r => CreditFields.GetValueOrDefault(r.Type) != "lyricist")
                : w.Relations));
            foreach (var group in relations.Where(r => CreditFields.ContainsKey(r.Type)).GroupBy(r => CreditFields[r.Type]))
            {
                var people = group.DistinctBy(r => r.Artist.Id.Length > 0 ? r.Artist.Id : r.Credit ?? r.Artist.Name).ToList();
                tags[group.Key] = Join(people.Select(r => RelationName(r, known, preferEnglishNames, sort: false)));
                if (group.Key == "composer")
                    tags["composersort"] = Join(people.Select(r => RelationName(r, known, preferEnglishNames, sort: true)));
            }
            tags["musicbrainz_workid"] = Join(track.Works.Select(w => w.Id).Distinct());
        }

        if (includeGenres && TopGenres(release, track) is { Count: > 0 } genres)
            tags["genre"] = Join(genres);

        return tags;
    }

    /// <summary>
    /// Relasi rilis ini berlaku untuk disc <paramref name="medium"/>: DJ mix dengan atribut "medium N" hanya untuk disc N,
    /// seperti Picard (DJ mix dengan atribut lain tidak pernah dipakai untuk seluruh rilis).
    /// </summary>
    private static bool AppliesTo(MbRelation relation, MbMedium medium) =>
        relation.Type != "mix-DJ"
        || relation.Attributes.Count == 0
        || relation.Attributes.Any(a => a.StartsWith("medium ", StringComparison.Ordinal)
                                        && int.TryParse(a.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                                        && number == medium.Position);

    /// <summary>
    /// Genre satu lagu seperti Picard: suara genre rilis, release group, dan rekamannya dijumlahkan, lalu diambil paling
    /// banyak 5 genre yang suaranya minimal 90% dari genre teratas. Seperti Picard juga, namanya ditulis dengan huruf awal
    /// kapital ("j-pop" menjadi "J-Pop") dan diurutkan menurut abjad, supaya sama dengan lagu yang diberi tag oleh Picard.
    /// </summary>
    public static IReadOnlyList<string> TopGenres(MbRelease release, MbTrack track)
    {
        var votes = release.Genres.Concat(track.Genres)
            .Where(g => g.Count > 0)
            .GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.First().Name, Count: g.Sum(x => x.Count)))
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Name, StringComparer.Ordinal)
            .ToList();
        if (votes.Count == 0)
            return [];
        int top = votes[0].Count;
        return votes.TakeWhile(g => g.Count * 100 >= top * MinGenreUsagePercent)
            .Take(MaxGenres)
            .Select(g => TitleCase(g.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Huruf pertama setiap kata dijadikan kapital, sisanya tetap, sama seperti fungsi titlecase di Picard: kata dipisah
    /// spasi, tanda baca, atau simbol pengubah ("j-pop" → "J-Pop", "r&amp;b" → "R&amp;B"), kecuali apostrof setelah huruf
    /// ("rock'n'roll" → "Rock'n'roll").
    /// </summary>
    public static string TitleCase(string text)
    {
        if (text.Length == 0)
            return text;
        var builder = new StringBuilder(text.Length);
        builder.Append(char.ToUpperInvariant(text[0]));
        bool capital = false;
        for (int i = 1; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\'' or '’' && char.IsLetter(text[i - 1]))
            {
                capital = false;
            }
            else if (IsWordBoundary(c))
            {
                capital = true;
            }
            else if (capital && char.IsLetter(c))
            {
                capital = false;
                c = char.ToUpperInvariant(c);
            }
            else
            {
                capital = false;
            }
            builder.Append(c);
        }
        return builder.ToString();
    }

    // Seperti iswbound di Picard: spasi, simbol pengubah, dan semua jenis tanda baca
    private static bool IsWordBoundary(char c) => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.SpaceSeparator
        or UnicodeCategory.ModifierSymbol or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
        or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
        or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;

    /// <summary>
    /// Artis di kredit rilis dan lagu-lagunya, yang datang lengkap dengan aliasnya. Artis di relasi datang tanpa alias, jadi
    /// nama bahasa Inggris seorang komposer hanya diketahui kalau ia juga muncul di kredit.
    /// </summary>
    private static Dictionary<string, MbArtist> KnownArtists(MbRelease release)
    {
        var known = new Dictionary<string, MbArtist>(StringComparer.Ordinal);
        foreach (var credit in release.Credits.Concat(release.Media.SelectMany(m => m.Tracks).SelectMany(t => t.Credits)))
        {
            if (credit.Artist.Id.Length > 0 && (!known.TryGetValue(credit.Artist.Id, out var seen) || seen.Aliases.Count < credit.Artist.Aliases.Count))
                known[credit.Artist.Id] = credit.Artist;
        }
        return known;
    }

    private static string RelationName(MbRelation relation, IReadOnlyDictionary<string, MbArtist> known, bool preferEnglishNames, bool sort)
    {
        var artist = known.GetValueOrDefault(relation.Artist.Id) ?? relation.Artist;
        return Name(new MbCredit(relation.Credit ?? artist.Name, "", artist), preferEnglishNames, sort);
    }

    /// <summary>Teks kredit utuh: nama-nama dengan joinphrase-nya, misalnya "A feat. B" atau "A × B".</summary>
    public static string CreditText(IReadOnlyList<MbCredit> credits, bool preferEnglishNames, bool sort) =>
        string.Concat(credits.Select(c => Name(c, preferEnglishNames, sort) + c.JoinPhrase)).Trim();

    private static string Name(MbCredit credit, bool preferEnglishNames, bool sort)
    {
        if (preferEnglishNames && EnglishAlias(credit.Artist) is { } alias)
            return sort ? (alias.SortName.Length > 0 ? alias.SortName : alias.Name) : alias.Name;

        // Nama sesuai yang tercetak di rilis; urutan sortir dari nama resmi artisnya
        return sort ? (credit.Artist.SortName.Length > 0 ? credit.Artist.SortName : credit.Name) : credit.Name;
    }

    /// <summary>Alias bahasa Inggris: yang ditandai primary lebih dulu, seperti Picard.</summary>
    private static MbAlias? EnglishAlias(MbArtist artist) =>
        artist.Aliases
            .Where(a => a.Locale is { } locale && (locale == "en" || locale.StartsWith("en_", StringComparison.Ordinal)) && a.Name.Length > 0)
            .OrderByDescending(a => a.Primary)
            .FirstOrDefault();

    private static string Join(IEnumerable<string?> values) =>
        string.Join(TagFields.Separator, values.Where(v => !string.IsNullOrWhiteSpace(v)));

    /// <summary>Judul album untuk mencari di MusicBrainz: tanpa akhiran " - Single"/" - EP" gaya Apple Music.</summary>
    public static string SearchTitle(string album) =>
        Regex.Replace(album, @"\s+-\s+(Single|EP)\s*$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
}
