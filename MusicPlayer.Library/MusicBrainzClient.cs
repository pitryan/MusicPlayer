using System.Globalization;
using System.Net;
using System.Text.Json;

namespace MusicPlayer.Library;

public sealed record MbAlias(string Name, string SortName, string? Locale, bool Primary);

public sealed record MbArtist(string Id, string Name, string SortName, IReadOnlyList<MbAlias> Aliases);

/// <summary>Satu nama di kredit artis, misalnya "25時、ナイトコードで。" dengan joinphrase " × " sebelum nama berikutnya.</summary>
public sealed record MbCredit(string Name, string JoinPhrase, MbArtist Artist);

/// <summary>
/// Relasi artis di rilis, rekaman, atau work, misalnya "composer", "lyricist", atau "producer". <see cref="Credit"/> adalah
/// nama yang tercetak ("credited as"), kalau berbeda dari nama artisnya. <see cref="Attributes"/>: atribut relasinya,
/// misalnya "medium 2" untuk DJ yang hanya me-mix disc 2.
/// </summary>
public sealed record MbRelation(string Type, MbArtist Artist, string? Credit)
{
    public IReadOnlyList<string> Attributes { get; init; } = [];
}

/// <summary>Karya (lagu sebagai komposisi) yang dibawakan sebuah rekaman, dengan komposer, penulis lirik, dan sebagainya.</summary>
public sealed record MbWork(string Id, string Title, IReadOnlyList<MbRelation> Relations)
{
    /// <summary>Rekamannya versi instrumental dari work ini (atribut "instrumental"): penulis liriknya tidak ikut, seperti di Picard.</summary>
    public bool Instrumental { get; init; }
}

/// <summary>Genre dengan jumlah suara pengguna MusicBrainz.</summary>
public sealed record MbGenre(string Name, int Count);

public sealed record MbTrack(string Id, int Position, string Number, string Title, int? LengthMs,
    IReadOnlyList<MbCredit> Credits, string RecordingId, IReadOnlyList<string> Isrcs)
{
    /// <summary>Relasi artis rekaman ini: producer, engineer, mix, arranger, dan sebagainya.</summary>
    public IReadOnlyList<MbRelation> Relations { get; init; } = [];

    /// <summary>Work yang dibawakan rekaman ini (biasanya satu; medley bisa beberapa).</summary>
    public IReadOnlyList<MbWork> Works { get; init; } = [];

    /// <summary>Genre rekaman ini.</summary>
    public IReadOnlyList<MbGenre> Genres { get; init; } = [];

    /// <summary>
    /// MusicBrainz tidak menyertakan relasi rekaman ini sama sekali (bukan kosong): ini terjadi pada rilis dengan lebih dari
    /// 500 rekaman. Credits dari <see cref="Relations"/> dan <see cref="Works"/> tidak bisa dipercaya lengkap.
    /// </summary>
    public bool RelationsMissing { get; init; }
}

public sealed record MbMedium(int Position, string? Format, string? Title, int TrackCount, IReadOnlyList<MbTrack> Tracks);

public sealed record MbLabel(string? Name, string? CatalogNumber);

/// <summary>
/// Satu rilis MusicBrainz. Hasil pencarian hanya berisi ringkasannya (media tanpa daftar lagu); lookup rilis berisi
/// semuanya. <see cref="Score"/> hanya ada di hasil pencarian (0–100).
/// </summary>
public sealed record MbRelease(
    string Id, string Title, IReadOnlyList<MbCredit> Credits, string? Date, string? Country, string? Status,
    string? Barcode, string? Asin, string? Language, string? Script, string? ReleaseGroupId, string? PrimaryType,
    IReadOnlyList<string> SecondaryTypes, string? FirstReleaseDate, IReadOnlyList<MbLabel> Labels,
    IReadOnlyList<MbMedium> Media, bool HasFrontCover, int Score)
{
    public int TrackCount => Media.Sum(m => m.TrackCount);

    /// <summary>Relasi artis rilis ini, berlaku untuk semua lagunya (misalnya producer album).</summary>
    public IReadOnlyList<MbRelation> Relations { get; init; } = [];

    /// <summary>Genre rilis ini dan release group-nya.</summary>
    public IReadOnlyList<MbGenre> Genres { get; init; } = [];
}

/// <summary>
/// Klien web service MusicBrainz (https://musicbrainz.org/doc/MusicBrainz_API) dan Cover Art Archive. Tanpa kunci API,
/// tapi wajib mengikuti aturannya: paling banyak 1 permintaan per detik dan User-Agent yang menyebut aplikasi serta
/// kontaknya. Gagal tersambung dan jawaban error dilempar sebagai exception.
/// </summary>
/// <summary>Hasil pencarian artis: nama, nama urut, alias, dan skor kecocokan dari MusicBrainz (0–100).</summary>
public sealed record MbArtistMatch(string Id, string Name, string SortName, int Score, IReadOnlyList<string> Aliases);

/// <summary>
/// Detail artis untuk halaman artis: jenis (Person, Group, ...), negara dan kota asal, tanggal lahir atau terbentuk,
/// dan tautan ke Wikidata/Wikipedia.
/// </summary>
public sealed record MbArtistDetails(string Id, string Name, string? Type, string? Area, string? BeginArea, string? Begin,
    string? WikidataId, string? WikipediaUrl);

public sealed class MusicBrainzClient
{
    private const string Api = "https://musicbrainz.org/ws/2/";
    private const string CoverArtArchive = "https://coverartarchive.org/release/";
    private const string UserAgent = "MusicPlayer/0.9 ( https://github.com/pitryan/MusicPlayer )";

    // Semua yang dibutuhkan untuk menulis tag seperti Picard, dalam satu permintaan: relasi artis rilis dan setiap
    // rekaman (producer, mix, ...), work setiap rekaman dengan relasi artisnya (composer, lyricist, ...), dan genre
    private const string ReleaseIncludes = "artist-credits+recordings+release-groups+labels+isrcs+media+aliases"
                                           + "+artist-rels+work-rels+recording-level-rels+work-level-rels+genres";

    // Sedikit di atas 1 detik, supaya jam yang tidak presisi tidak membuat permintaan terlalu rapat
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(1100);

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastRequestUtc = DateTime.MinValue;

    public MusicBrainzClient(HttpClient http) => _http = http;

    /// <summary>Rilis yang cocok dengan judul album dan artis, yang paling cocok lebih dulu (paling banyak 25).</summary>
    public async Task<IReadOnlyList<MbRelease>> SearchReleasesAsync(string album, string artist, CancellationToken ct)
    {
        // Sintaks pencarian Lucene; tanda kutip membuat judul dicari sebagai frasa
        string query = $"release:\"{EscapeQuery(album)}\"";
        if (artist.Trim().Length > 0)
            query += $" AND artist:\"{EscapeQuery(artist)}\"";

        using var json = await GetJsonAsync($"{Api}release/?query={Uri.EscapeDataString(query)}&limit=25&fmt=json", ct).ConfigureAwait(false);
        if (!json.RootElement.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
            return [];
        return releases.EnumerateArray().Select(ReadRelease).ToList();
    }

    /// <summary>Artis yang cocok dengan nama ini, skor tertinggi lebih dulu (paling banyak 10).</summary>
    public async Task<IReadOnlyList<MbArtistMatch>> SearchArtistsAsync(string name, CancellationToken ct)
    {
        string query = $"artist:\"{EscapeQuery(name)}\"";
        using var json = await GetJsonAsync($"{Api}artist/?query={Uri.EscapeDataString(query)}&limit=10&fmt=json", ct).ConfigureAwait(false);
        if (!json.RootElement.TryGetProperty("artists", out var artists) || artists.ValueKind != JsonValueKind.Array)
            return [];
        return artists.EnumerateArray().Select(a => new MbArtistMatch(
            Text(a, "id") ?? "",
            Text(a, "name") ?? "",
            Text(a, "sort-name") ?? "",
            a.TryGetProperty("score", out var score) && score.TryGetInt32(out int value) ? value : 0,
            a.TryGetProperty("aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Array
                ? aliases.EnumerateArray().Select(x => Text(x, "name")).OfType<string>().ToList()
                : [])).ToList();
    }

    /// <summary>Satu artis dengan semua aliasnya (nama dalam bahasa lain, romaji).</summary>
    public async Task<MbArtist> GetArtistAsync(string artistId, CancellationToken ct)
    {
        using var json = await GetJsonAsync($"{Api}artist/{Uri.EscapeDataString(artistId)}?inc=aliases&fmt=json", ct).ConfigureAwait(false);
        return ReadArtist(json.RootElement);
    }

    /// <summary>Detail satu artis, dengan relasi URL-nya (Wikidata, Wikipedia).</summary>
    public async Task<MbArtistDetails> GetArtistDetailsAsync(string artistId, CancellationToken ct)
    {
        using var json = await GetJsonAsync($"{Api}artist/{Uri.EscapeDataString(artistId)}?inc=url-rels&fmt=json", ct).ConfigureAwait(false);
        var root = json.RootElement;
        string? wikidata = null, wikipedia = null;
        if (root.TryGetProperty("relations", out var relations) && relations.ValueKind == JsonValueKind.Array)
        {
            foreach (var relation in relations.EnumerateArray())
            {
                string? url = relation.TryGetProperty("url", out var u) ? Text(u, "resource") : null;
                switch (Text(relation, "type"))
                {
                    case "wikidata" when url is not null:
                        wikidata ??= url[(url.LastIndexOf('/') + 1)..];
                        break;
                    case "wikipedia" when url is not null:
                        wikipedia ??= url;
                        break;
                }
            }
        }
        return new MbArtistDetails(
            Text(root, "id") ?? artistId,
            Text(root, "name") ?? "",
            Text(root, "type"),
            root.TryGetProperty("area", out var area) && area.ValueKind == JsonValueKind.Object ? Text(area, "name") : null,
            root.TryGetProperty("begin-area", out var beginArea) && beginArea.ValueKind == JsonValueKind.Object ? Text(beginArea, "name") : null,
            root.TryGetProperty("life-span", out var lifeSpan) && lifeSpan.ValueKind == JsonValueKind.Object ? Text(lifeSpan, "begin") : null,
            wikidata,
            wikipedia);
    }

    /// <summary>Isi lengkap satu rilis: semua disc dan lagu, kredit, label, ISRC, alias artis, relasi, work, dan genre.</summary>
    public async Task<MbRelease> GetReleaseAsync(string releaseId, CancellationToken ct)
    {
        using var json = await GetJsonAsync($"{Api}release/{Uri.EscapeDataString(releaseId)}?inc={ReleaseIncludes}&fmt=json", ct).ConfigureAwait(false);
        return ReadRelease(json.RootElement);
    }

    /// <summary>Cover depan dari Cover Art Archive dalam ukuran 250, 500, atau 1200 piksel; null kalau tidak ada.</summary>
    public async Task<byte[]?> GetFrontCoverAsync(string releaseId, int size, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{CoverArtArchive}{Uri.EscapeDataString(releaseId)}/front-{size}");
        request.Headers.UserAgent.ParseAdd(UserAgent);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        // MusicBrainz menjawab 503 ("server is currently busy") kalau sedang ramai, juga karena klien lain, dan 429 kalau
        // terlalu rapat. Dicoba lagi dengan jeda yang makin panjang (atau selama Retry-After), seperti Picard.
        for (int attempt = 0; ; attempt++)
        {
            await WaitTurnAsync(ct).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (IsTemporary(response.StatusCode) && attempt < RetryWaits.Length)
            {
                var wait = response.Headers.RetryAfter?.Delta is { } after && after > TimeSpan.Zero
                    ? (after < MaximumRetryWait ? after : MaximumRetryWait)
                    : RetryWaits[attempt];
                await Task.Delay(wait, ct).ConfigureAwait(false);
                continue;
            }

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        }
    }

    private static readonly TimeSpan[] RetryWaits = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];
    private static readonly TimeSpan MaximumRetryWait = TimeSpan.FromSeconds(30);

    /// <summary>Jawaban yang biasanya hilang sendiri: server sibuk atau permintaan terlalu rapat.</summary>
    public static bool IsTemporary(HttpStatusCode? status) =>
        status is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway
            or HttpStatusCode.GatewayTimeout;

    /// <summary>Menunggu sampai boleh mengirim permintaan berikutnya (aturan 1 permintaan per detik).</summary>
    private async Task WaitTurnAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var wait = _lastRequestUtc + MinimumInterval - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, ct).ConfigureAwait(false);
            _lastRequestUtc = DateTime.UtcNow;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string EscapeQuery(string text) => text.Trim().Replace("\\", "\\\\").Replace("\"", "\\\"");

    // ── Membaca JSON (manual, supaya tetap jalan saat publish dengan trimming) ──

    private static MbRelease ReadRelease(JsonElement e)
    {
        var group = Object(e, "release-group");
        var text = Object(e, "text-representation");
        var media = Array(e, "media").Select(ReadMedium).ToList();
        return new MbRelease(
            Text(e, "id") ?? "",
            Text(e, "title") ?? "",
            ReadCredits(e),
            Text(e, "date"),
            Text(e, "country"),
            Text(e, "status"),
            Text(e, "barcode"),
            Text(e, "asin"),
            text is { } t ? Text(t, "language") : null,
            text is { } t2 ? Text(t2, "script") : null,
            group is { } g ? Text(g, "id") : null,
            group is { } g2 ? Text(g2, "primary-type") : null,
            group is { } g3 ? Array(g3, "secondary-types").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [],
            group is { } g4 ? Text(g4, "first-release-date") : null,
            Array(e, "label-info").Select(l => new MbLabel(Object(l, "label") is { } label ? Text(label, "name") : null, Text(l, "catalog-number"))).ToList(),
            media,
            Object(e, "cover-art-archive") is { } caa && caa.TryGetProperty("front", out var front) && front.ValueKind == JsonValueKind.True,
            e.TryGetProperty("score", out var score) && score.ValueKind == JsonValueKind.Number ? score.GetInt32() : 0)
        {
            Relations = ReadArtistRelations(e),
            Genres = ReadGenres(e).Concat(group is { } g5 ? ReadGenres(g5) : []).ToList(),
        };
    }

    private static MbMedium ReadMedium(JsonElement m)
    {
        var tracks = Array(m, "tracks").Select(ReadTrack).ToList();
        int count = Number(m, "track-count") ?? tracks.Count;
        return new MbMedium(Number(m, "position") ?? 1, Text(m, "format"), Text(m, "title"), count, tracks);
    }

    private static MbTrack ReadTrack(JsonElement t)
    {
        var recording = Object(t, "recording");
        var credits = ReadCredits(t);
        // Kredit lagu kadang hanya ada di recording-nya
        if (credits.Count == 0 && recording is { } r)
            credits = ReadCredits(r);
        return new MbTrack(
            Text(t, "id") ?? "",
            Number(t, "position") ?? 0,
            Text(t, "number") ?? "",
            Text(t, "title") ?? (recording is { } r2 ? Text(r2, "title") : null) ?? "",
            Number(t, "length") ?? (recording is { } r3 ? Number(r3, "length") : null),
            credits,
            recording is { } r4 ? Text(r4, "id") ?? "" : "",
            recording is { } r5 ? Array(r5, "isrcs").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [])
        {
            Relations = recording is { } r6 ? ReadArtistRelations(r6) : [],
            Works = recording is { } r7
                ? Array(r7, "relations")
                    .Where(x => Text(x, "target-type") == "work" && Text(x, "type") == "performance" && Object(x, "work") is not null)
                    .Select(x => (Work: Object(x, "work")!.Value,
                        Instrumental: Array(x, "attributes").Any(a => a.ValueKind == JsonValueKind.String && a.GetString() == "instrumental")))
                    .Select(p => new MbWork(Text(p.Work, "id") ?? "", Text(p.Work, "title") ?? "", ReadArtistRelations(p.Work))
                    {
                        Instrumental = p.Instrumental,
                    })
                    .ToList()
                : [],
            Genres = recording is { } r8 ? ReadGenres(r8) : [],
            // Lookup rilis selalu meminta relasi rekaman: kalau kuncinya tidak ada, MusicBrainz sengaja melewatinya
            RelationsMissing = recording is { } r9 && !r9.TryGetProperty("relations", out _),
        };
    }

    private static List<MbRelation> ReadArtistRelations(JsonElement e) =>
        Array(e, "relations")
            .Where(x => Text(x, "target-type") == "artist" && Text(x, "type") is not null && Object(x, "artist") is not null)
            .Select(x => new MbRelation(Text(x, "type")!, ReadArtist(Object(x, "artist")!.Value), Text(x, "target-credit"))
            {
                Attributes = Array(x, "attributes").Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!).ToList(),
            })
            .ToList();

    private static List<MbGenre> ReadGenres(JsonElement e) =>
        Array(e, "genres")
            .Where(x => Text(x, "name") is not null)
            .Select(x => new MbGenre(Text(x, "name")!, Number(x, "count") ?? 0))
            .ToList();

    private static List<MbCredit> ReadCredits(JsonElement e) =>
        Array(e, "artist-credit").Select(c =>
        {
            var mbArtist = Object(c, "artist") is { } artist ? ReadArtist(artist) : new MbArtist("", "", "", []);
            return new MbCredit(Text(c, "name") ?? mbArtist.Name, Text(c, "joinphrase") ?? "", mbArtist);
        }).ToList();

    private static MbArtist ReadArtist(JsonElement a) => new(
        Text(a, "id") ?? "",
        Text(a, "name") ?? "",
        Text(a, "sort-name") ?? "",
        Array(a, "aliases").Select(x => new MbAlias(Text(x, "name") ?? "", Text(x, "sort-name") ?? "", Text(x, "locale"),
            x.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True)).ToList());

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private static int? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static JsonElement? Object(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}
