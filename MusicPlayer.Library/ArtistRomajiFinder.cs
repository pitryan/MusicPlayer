namespace MusicPlayer.Library;

/// <summary>
/// Romaji nama artis dari MusicBrainz, untuk nama folder (Organize Files). Hanya untuk nama yang bukan huruf Latin; hasilnya
/// disimpan di database (LibraryDatabase.SaveMusicBrainzRomaji), jadi setiap artis cukup dicari sekali.
/// </summary>
public static class ArtistRomajiFinder
{
    /// <summary>
    /// Mencari artis ini di MusicBrainz: lewat MBID-nya kalau ada, kalau tidak lewat pencarian nama yang hasilnya harus persis
    /// sama. Null kalau artisnya tidak ditemukan atau tidak punya nama Latin. Error jaringan diteruskan ke pemanggil.
    /// </summary>
    public static async Task<(string? Romaji, string? Mbid)> FindAsync(MusicBrainzClient client, string name, string? mbid,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(mbid))
        {
            var matches = await client.SearchArtistsAsync(name, ct).ConfigureAwait(false);
            var exact = matches.Where(m => m.Score >= 90 && string.Equals(m.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count != 1)
                return (null, null); // tidak ada, atau beberapa artis bernama sama: tidak ditebak
            mbid = exact[0].Id;
        }
        var artist = await client.GetArtistAsync(mbid, ct).ConfigureAwait(false);
        return (Choose(artist), mbid);
    }

    /// <summary>
    /// Nama Latin terbaik untuk artis ini: alias bahasa Inggris (yang primary lebih dulu, seperti preferEnglishNames di
    /// MusicBrainzTagger), lalu alias romaji Jepang, lalu nama urut dengan "Nama Belakang, Nama Depan" dibalik, lalu alias
    /// Latin lainnya. Null kalau namanya sendiri sudah Latin atau tidak ada nama Latin.
    /// </summary>
    public static string? Choose(MbArtist artist)
    {
        if (!LibraryOrganizer.NeedsRomaji(artist.Name))
            return null;
        bool Latin(string text) => text.Trim().Length > 0 && !LibraryOrganizer.NeedsRomaji(text);
        var aliases = artist.Aliases.Where(a => Latin(a.Name)).OrderByDescending(a => a.Primary).ToList();

        if (aliases.FirstOrDefault(a => a.Locale is { } l && (l == "en" || l.StartsWith("en_", StringComparison.Ordinal))) is { } english)
            return english.Name.Trim();
        if (aliases.FirstOrDefault(a => a.Locale is { } l && l.StartsWith("ja", StringComparison.Ordinal)
                                        && l.Contains("Latn", StringComparison.OrdinalIgnoreCase)) is { } romaji)
            return romaji.Name.Trim();
        if (Latin(artist.SortName))
            return Unsort(artist.SortName);
        return aliases.FirstOrDefault()?.Name.Trim();
    }

    /// <summary>
    /// Romaji artis-artis di kredit rilis yang sudah dimuat (rilis MusicBrainz membawa alias artisnya), tanpa permintaan
    /// baru: per nama yang tercetak di kredit dan nama resmi artisnya. Hanya artis yang punya nama Latin.
    /// </summary>
    public static IReadOnlyDictionary<string, (string Romaji, string Mbid)> FromCredits(IEnumerable<MbCredit> credits)
    {
        var found = new Dictionary<string, (string Romaji, string Mbid)>(StringComparer.OrdinalIgnoreCase);
        foreach (var credit in credits)
        {
            if (Choose(credit.Artist) is not { } romaji)
                continue;
            foreach (string name in new[] { credit.Name, credit.Artist.Name })
            {
                if (name.Trim().Length > 0)
                    found.TryAdd(name.Trim(), (romaji, credit.Artist.Id));
            }
        }
        return found;
    }

    // "Yonezu, Kenshi" → "Kenshi Yonezu". Nama urut dengan beberapa koma (misalnya beberapa orang) dibiarkan.
    private static string Unsort(string sortName)
    {
        string[] parts = sortName.Split(", ");
        return parts.Length == 2 ? $"{parts[1].Trim()} {parts[0].Trim()}" : sortName.Trim();
    }
}
