namespace MusicPlayer.Library;

/// <summary>Kenapa lagu dari MusicBrainz tidak diisi otomatis, walaupun ada field yang kosong.</summary>
public enum MbSongProblem
{
    None,

    /// <summary>
    /// Tag ID3v2.3 (atau lebih lama), atau daftar kredit IPLS: kreditnya terbaca kosong, dan menyimpannya sebagai ID3v2.4
    /// bisa menghapus kredit yang ada (lihat TagEditor.ReadFieldsAsShown).
    /// </summary>
    OldId3Tag,

    /// <summary>File read-only: tidak bisa ditulis.</summary>
    ReadOnly,

    /// <summary>FLAC yang metadata-nya hampir 4 MB: tag tambahan akan membuatnya tidak bisa diputar di Windows (CoverLimits).</summary>
    NearSizeLimit,

    /// <summary>
    /// Sebagian tag ID3-nya rusak dan tidak terbaca (lihat Id3TagCheck): field di bagian itu terbaca kosong padahal terisi,
    /// dan menyimpannya akan membuang bagian itu, termasuk gambar cover.
    /// </summary>
    DamagedTag,
}

/// <summary>
/// Satu lagu yang pernah diberi tag dari rilis MusicBrainz (ID rilisnya ada di tag-nya), dibaca oleh
/// <see cref="MusicBrainzGaps.Read"/>. <see cref="Empty"/>: field yang bisa diisi dari MusicBrainz, masih kosong di file ini,
/// dan bisa disimpan di format tag-nya. <see cref="Artist"/>: artis di file, untuk menulis nama seperti yang sudah dipakai.
/// </summary>
public sealed record MbTaggedSong(string Path, string ReleaseId, string? TrackId, string? RecordingId, int? Disc, int? Track,
    string Title, IReadOnlySet<string> Empty)
{
    public string Artist { get; init; } = "";

    public MbSongProblem Problem { get; init; }

    /// <summary>Ada yang mungkin bisa diisi: minimal satu credit atau genre masih kosong.</summary>
    public bool HasGaps => MusicBrainzGaps.VisibleKeys.Any(Empty.Contains);

    /// <summary>Credit dan genre yang masih kosong (tanpa urutan nama komposer dan ID work).</summary>
    public IReadOnlySet<string> Gaps => MusicBrainzGaps.VisibleKeys.Where(Empty.Contains).ToHashSet(StringComparer.Ordinal);

    /// <summary>Perlu diperiksa di MusicBrainz: ada yang kosong, dan file-nya aman ditulis.</summary>
    public bool CanFill => HasGaps && Problem == MbSongProblem.None;

    /// <summary>
    /// Pengenal lagu ini di rilisnya, untuk mengingat lagu mana yang sudah diperiksa: ID track rilis, ID rekaman, atau
    /// path-nya. ID tidak berubah kalau file-nya dipindah.
    /// </summary>
    public string Key => (TrackId ?? RecordingId ?? Path).ToLowerInvariant();
}

/// <summary>
/// Yang akan ditambahkan dari MusicBrainz ke satu lagu: hanya field yang masih kosong di file-nya. <see cref="TrackId"/>,
/// <see cref="RecordingId"/>, <see cref="Disc"/>, <see cref="Track"/>, dan <see cref="Title"/>: lagu itu di file saat
/// diperiksa, supaya tidak ada yang ditulis kalau lagunya sudah diberi tag lain sementara itu.
/// </summary>
public sealed record MbGapFill(string Path, string ReleaseId, IReadOnlyDictionary<string, string> Changes)
{
    public string? TrackId { get; init; }

    public string? RecordingId { get; init; }

    public int? Disc { get; init; }

    public int? Track { get; init; }

    public string Title { get; init; } = "";

    /// <summary>Nama field yang ditunjukkan ke pengguna, urut seperti <see cref="MusicBrainzGaps.VisibleKeys"/>.</summary>
    public IReadOnlyList<string> Labels =>
        MusicBrainzGaps.VisibleKeys.Where(Changes.ContainsKey).Select(k => TagFields.Get(k).Label).ToList();

    /// <summary>Isinya per field, satu baris per field: "Lyricist: Miku Nakamura".</summary>
    public string Summary =>
        string.Join("\n", MusicBrainzGaps.VisibleKeys.Where(Changes.ContainsKey).Select(k => $"{TagFields.Get(k).Label}: {Changes[k]}"));
}

/// <summary>
/// Hasil memeriksa satu rilis: lagu yang bisa diisi, dan lagu yang tidak ditemukan di rilis itu (misalnya rilisnya sudah
/// disunting di MusicBrainz). <see cref="TooLarge"/>: MusicBrainz tidak mengirim relasi rekamannya (rilis yang sangat besar),
/// jadi tidak ada yang diisi. <see cref="Done"/>: tidak ada yang tersisa, jadi rilisnya dicatat sebagai sudah diperiksa,
/// bersama <see cref="Songs"/>: setiap lagu yang diperiksa (<see cref="MbTaggedSong.Key"/>) dan field yang kosong saat itu.
/// </summary>
public sealed record MbReleaseCheck(string ReleaseId, IReadOnlyList<MbGapFill> Fills, IReadOnlyList<MbTaggedSong> NotFound)
{
    public bool TooLarge { get; init; }

    public IReadOnlyDictionary<string, IReadOnlySet<string>> Songs { get; init; } = new Dictionary<string, IReadOnlySet<string>>();

    public bool Done => !TooLarge && Fills.Count == 0 && NotFound.Count == 0;
}

/// <summary>
/// Rilis yang sudah diperiksa tanpa sisa: kapan, lagu mana saja (<see cref="MbTaggedSong.Key"/>), dan field apa yang kosong
/// di setiap lagu saat itu (null kalau tidak tercatat, yaitu catatan dari versi sebelumnya).
/// </summary>
public sealed record MbCheckRecord(DateTime CheckedUtc, IReadOnlyDictionary<string, IReadOnlySet<string>?> Songs);

/// <summary>
/// Tag semua lagu library yang dibaca <see cref="MusicBrainzGaps.ReadAll"/>: lagu yang punya ID rilis MusicBrainz, lagu tanpa
/// ID itu, dan file yang tidak bisa dibaca.
/// </summary>
public sealed record MbLibraryRead(IReadOnlyList<MbTaggedSong> Songs, IReadOnlyList<string> NotTagged, IReadOnlyList<string> Unreadable);

/// <summary>
/// Library Health "Missing credits and genres": credits (composer, lyricist, producer, ...) dan genre yang masih kosong di
/// lagu yang pernah diberi tag dari MusicBrainz diisi dari rilis yang sama (ID-nya ada di tag lagu itu), dengan aturan
/// yang sama seperti halaman MusicBrainz (MusicBrainzTagger.BuildTags). Nilai yang sudah ada tidak pernah diganti. Lagu
/// tanpa ID rilis tidak dicocokkan sendiri: rilisnya dipilih pengguna di halaman MusicBrainz.
/// </summary>
public static class MusicBrainzGaps
{
    /// <summary>Field yang diisi kalau kosong: credits dari relasi MusicBrainz, lalu genre.</summary>
    public static readonly IReadOnlyList<string> VisibleKeys =
        ["composer", "lyricist", "writer", "arranger", "producer", "engineer", "mixer", "djmixer", "remixer", "conductor", "genre"];

    // Ikut diisi bersama field di atas (urutan nama komposer dan ID work-nya), tapi tidak membuat lagu tercantum sendiri
    private static readonly string[] CompanionKeys = ["composersort", "musicbrainz_workid"];

    /// <summary>Rilis yang sudah diperiksa tanpa sisa tidak diperiksa lagi selama ini: data MusicBrainz jarang berubah.</summary>
    public static readonly TimeSpan RecheckAfter = TimeSpan.FromDays(90);

    // FLAC dengan metadata sedekat ini ke batas Windows tidak diisi: TagLib bisa menambah blok padding 4 KB saat menulis
    private const long SizeLimitMargin = 16 * 1024;

    private static readonly IReadOnlyList<TagField> Fields =
        new[] { "musicbrainz_albumid", "musicbrainz_trackid", "musicbrainz_recordingid", "discnumber", "tracknumber", "title", "artist" }
            .Concat(VisibleKeys)
            .Concat(CompanionKeys)
            .Select(TagFields.Get)
            .ToList();

    /// <summary>
    /// Lagu ini, kalau tag-nya berisi ID rilis MusicBrainz; null kalau tidak. Field yang hanya ada di tag lama (ID3v1, APE)
    /// dihitung terisi, seperti di editor tag. Tanpa <paramref name="includeGenres"/> (pengguna mematikan "Save genres from
    /// MusicBrainz"), genre yang kosong tidak dihitung. Melempar exception kalau file-nya tidak bisa dibaca.
    /// </summary>
    public static MbTaggedSong? Read(string path, bool includeGenres = true)
    {
        var (format, values, oldId3, damagedId3) = TagEditor.ReadFieldsAsShown(path, Fields);
        string? First(string key) => values.TryGetValue(key, out var v) ? v[0].Trim() : null;

        if (First("musicbrainz_albumid") is not { } album || !Guid.TryParse(album, out var releaseId) || releaseId == Guid.Empty)
            return null;
        var empty = VisibleKeys.Concat(CompanionKeys)
            .Where(k => TagFields.Get(k).IsSupported(format) && !values.ContainsKey(k) && (includeGenres || k != "genre"))
            .ToHashSet(StringComparer.Ordinal);
        return new MbTaggedSong(path, releaseId.ToString("D"), First("musicbrainz_trackid"), First("musicbrainz_recordingid"),
            Number(First("discnumber")), Number(First("tracknumber")), First("title") ?? "", empty)
        {
            Artist = values.TryGetValue("artist", out var artist) ? string.Join(TagFields.Separator, artist) : "",
            Problem = damagedId3 ? MbSongProblem.DamagedTag
                : oldId3 ? MbSongProblem.OldId3Tag
                : File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly) ? MbSongProblem.ReadOnly
                : NearSizeLimit(path) ? MbSongProblem.NearSizeLimit
                : MbSongProblem.None,
        };
    }

    private static bool NearSizeLimit(string path)
    {
        if (!CoverLimits.IsFlac(path))
            return false;
        long size = FlacArtwork.MetadataBytes(path);
        // FLAC yang sudah melewati batas tetap boleh disunting (diperbaiki lewat bagian cover di Library Health)
        return size <= CoverLimits.WindowsFlacMetadataLimit && size > CoverLimits.WindowsFlacMetadataLimit - SizeLimitMargin;
    }

    private static int? Number(string? text) =>
        text is not null && int.TryParse(text.Split('/')[0].Trim(), out int number) && number > 0 ? number : null;

    /// <summary>
    /// Membaca tag semua lagu ini (urut menurut path). Lagu tanpa ID rilis MusicBrainz, dan file yang tidak bisa dibaca
    /// (hilang, terkunci, atau rusak), hanya dicatat. Membaca disk, jadi panggil di luar UI thread.
    /// </summary>
    public static MbLibraryRead ReadAll(IReadOnlyList<string> paths, IProgress<int>? progress = null, CancellationToken ct = default,
        bool includeGenres = true)
    {
        var songs = new List<MbTaggedSong>();
        var notTagged = new List<string>();
        var unreadable = new List<string>();
        for (int i = 0; i < paths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i % 20 == 0)
                progress?.Report(i);
            try
            {
                if (Read(paths[i], includeGenres) is { } song)
                    songs.Add(song);
                else
                    notTagged.Add(paths[i]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                unreadable.Add(paths[i]); // hanya dibaca: file yang bermasalah dilewati, sama seperti scan library
            }
        }
        progress?.Report(paths.Count);
        return new MbLibraryRead(songs.OrderBy(s => s.Path, StringComparer.CurrentCultureIgnoreCase).ToList(), notTagged, unreadable);
    }

    /// <summary>
    /// Rilis yang perlu diperiksa, dengan lagu-lagunya yang bisa diisi (satu permintaan ke MusicBrainz per rilis), urut
    /// menurut lagu pertamanya. Rilis dilewati kalau sudah diperiksa kurang dari <see cref="RecheckAfter"/> yang lalu dan
    /// semua lagunya ikut diperiksa saat itu dengan field kosong yang sama atau lebih banyak; lagu yang baru ditambahkan,
    /// atau field yang sejak itu dikosongkan, membuat rilisnya diperiksa lagi.
    /// </summary>
    public static IReadOnlyList<IGrouping<string, MbTaggedSong>> Due(IEnumerable<MbTaggedSong> songs,
        IReadOnlyDictionary<string, MbCheckRecord> checks, DateTime nowUtc) =>
        songs.Where(s => s.CanFill)
            .GroupBy(s => s.ReleaseId, StringComparer.OrdinalIgnoreCase)
            .Where(g => !RecentlyChecked(g.Key, g, checks, nowUtc))
            .ToList();

    /// <summary>
    /// Rilis ini sudah diperiksa belum lama ini, bersama semua lagu ini, dan setiap field yang sekarang kosong juga sudah
    /// kosong saat itu (jadi sudah dicari di MusicBrainz). Salinan kedua lagu yang sama (ID-nya sama) dengan field kosong
    /// yang lain juga membuat rilisnya diperiksa lagi.
    /// </summary>
    public static bool RecentlyChecked(string releaseId, IEnumerable<MbTaggedSong> songs,
        IReadOnlyDictionary<string, MbCheckRecord> checks, DateTime nowUtc) =>
        checks.TryGetValue(releaseId, out var record)
        && nowUtc - record.CheckedUtc < RecheckAfter
        && songs.All(s => record.Songs.TryGetValue(s.Key, out var empty) && empty is not null && s.Gaps.IsSubsetOf(empty));

    /// <summary>Lagu-lagu ini dengan field yang kosong di setiap lagu; salinan dengan ID yang sama digabung.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> CheckedSongs(IEnumerable<MbTaggedSong> songs) =>
        songs.GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.SelectMany(s => s.Gaps).ToHashSet(StringComparer.Ordinal),
                StringComparer.OrdinalIgnoreCase);

    /// <summary>Memeriksa lagu-lagu dari satu rilis dengan isi rilis itu dari MusicBrainz.</summary>
    public static MbReleaseCheck Check(MbRelease release, string releaseId, IEnumerable<MbTaggedSong> songs, bool preferEnglishNames)
    {
        var list = songs.ToList();
        var checkedSongs = CheckedSongs(list);
        if (release.Media.SelectMany(m => m.Tracks).Any(t => t.RelationsMissing))
            return new MbReleaseCheck(releaseId, [], []) { TooLarge = true, Songs = checkedSongs };

        var fills = new List<MbGapFill>();
        var notFound = new List<MbTaggedSong>();
        foreach (var song in list)
        {
            if (FindTrack(release, song) is not { } found)
            {
                notFound.Add(song);
                continue;
            }
            var changes = Fill(song, release, found.Medium, found.Track, preferEnglishNames);
            if (changes.Count > 0)
                fills.Add(new MbGapFill(song.Path, song.ReleaseId, changes)
                {
                    TrackId = song.TrackId,
                    RecordingId = song.RecordingId,
                    Disc = song.Disc,
                    Track = song.Track,
                    Title = song.Title,
                });
        }
        return new MbReleaseCheck(releaseId, fills, notFound) { Songs = checkedSongs };
    }

    /// <summary>
    /// Lagu ini di rilisnya: lewat ID track rilis, lalu ID rekaman (credits dan genre yang diisi datang dari rekamannya,
    /// jadi rekaman yang muncul dua kali memberi isi yang sama), lalu nomor disc dan track dengan judul yang sama, karena ID
    /// track berubah kalau rilisnya disunting di MusicBrainz. Null kalau tidak ada yang pasti.
    /// </summary>
    public static (MbMedium Medium, MbTrack Track)? FindTrack(MbRelease release, MbTaggedSong song)
    {
        var all = release.Media.SelectMany(m => m.Tracks.Select(t => (Medium: m, Track: t))).ToList();
        bool SameNumber((MbMedium Medium, MbTrack Track) x) =>
            song.Track is { } number && x.Track.Position == number && x.Medium.Position == (song.Disc ?? 1);

        if (song.TrackId is { Length: > 0 } trackId
            && all.Where(x => string.Equals(x.Track.Id, trackId, StringComparison.OrdinalIgnoreCase)).ToList() is [var byTrack])
            return byTrack;

        if (song.RecordingId is { Length: > 0 } recordingId)
        {
            var byRecording = all.Where(x => string.Equals(x.Track.RecordingId, recordingId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byRecording.Count > 0)
                return byRecording.Where(SameNumber).ToList() is [var numbered, ..] ? numbered : byRecording[0];
        }

        if (all.Where(SameNumber).ToList() is [var sameNumber])
        {
            string title = MusicBrainzTagger.NormalizeTitle(song.Title);
            if (title.Length > 0 && title == MusicBrainzTagger.NormalizeTitle(sameNumber.Track.Title))
                return sameNumber;
        }
        return null;
    }

    /// <summary>
    /// Yang bisa ditambahkan dari track ini ke lagu ini: credit dan genre yang kosong di file dan ada di MusicBrainz,
    /// ditambah urutan nama komposer (kalau komposernya ikut diisi) dan ID work-nya (kalau masih kosong). Kosong kalau
    /// MusicBrainz tidak punya apa-apa lagi untuk lagu ini. Nama ditulis seperti artis yang sudah ada di file (nama asli
    /// atau bahasa Inggris); kalau tidak bisa ditentukan, menurut <paramref name="preferEnglishNames"/>.
    /// </summary>
    public static Dictionary<string, string> Fill(MbTaggedSong song, MbRelease release, MbMedium medium, MbTrack track,
        bool preferEnglishNames)
    {
        bool english = EnglishLikeTheFile(song, release, track) ?? preferEnglishNames;
        var tags = MusicBrainzTagger.BuildTags(release, medium, track, english, includeGenres: true);
        string? From(string key) =>
            song.Empty.Contains(key) && tags.TryGetValue(key, out var value) && value.Trim().Length > 0 ? value : null;

        var changes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in VisibleKeys)
        {
            if (From(key) is { } value)
                changes[key] = value;
        }
        if (changes.Count == 0)
            return changes;
        if (changes.ContainsKey("composer") && From("composersort") is { } sort)
            changes["composersort"] = sort;
        if (From("musicbrainz_workid") is { } work)
            changes["musicbrainz_workid"] = work;
        return changes;
    }

    /// <summary>
    /// Artis di file ini ditulis dengan nama bahasa Inggris (true) atau nama aslinya (false), menurut kredit lagu di
    /// MusicBrainz. Null kalau tidak bisa ditentukan: keduanya sama (tidak ada alias), atau file memakai nama lain.
    /// </summary>
    private static bool? EnglishLikeTheFile(MbTaggedSong song, MbRelease release, MbTrack track)
    {
        if (song.Artist.Length == 0)
            return null;
        var credits = track.Credits.Count > 0 ? track.Credits : release.Credits;
        string english = MusicBrainzTagger.CreditText(credits, preferEnglishNames: true, sort: false);
        string native = MusicBrainzTagger.CreditText(credits, preferEnglishNames: false, sort: false);
        if (string.Equals(english, native, StringComparison.Ordinal))
            return null;
        if (string.Equals(song.Artist, english, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(song.Artist, native, StringComparison.OrdinalIgnoreCase))
            return false;
        return null;
    }

    /// <summary>
    /// Perubahan <paramref name="fill"/> yang masih boleh ditulis, menurut lagu yang dibaca ulang tepat sebelum disimpan
    /// (<paramref name="now"/>): field yang sementara itu sudah terisi (misalnya disunting di editor tag) dilewati. Null
    /// kalau tidak ada yang boleh ditulis karena lagunya berubah: sekarang lagu lain (ID rilis, track, atau rekamannya,
    /// nomor disc atau track-nya, atau judulnya berubah), tidak lagi dari MusicBrainz, atau tag-nya sekarang tidak aman
    /// ditulis (ID3 lama atau rusak, read-only, hampir 4 MB).
    /// </summary>
    public static Dictionary<string, string>? StillEmpty(MbGapFill fill, MbTaggedSong? now)
    {
        if (now is null
            || now.Problem != MbSongProblem.None
            || !string.Equals(now.ReleaseId, fill.ReleaseId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(now.TrackId, fill.TrackId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(now.RecordingId, fill.RecordingId, StringComparison.OrdinalIgnoreCase)
            || now.Disc != fill.Disc
            || now.Track != fill.Track
            || MusicBrainzTagger.NormalizeTitle(now.Title) != MusicBrainzTagger.NormalizeTitle(fill.Title))
            return null;
        var changes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in fill.Changes)
        {
            if (now.Empty.Contains(key))
                changes[key] = value;
        }
        if (!changes.ContainsKey("composer"))
            changes.Remove("composersort");
        // Yang tersisa hanya ID work: tidak ada lagi yang ditunjukkan ke pengguna untuk diisi
        if (!VisibleKeys.Any(changes.ContainsKey))
            changes.Clear();
        return changes;
    }

    /// <summary>
    /// Selesai setelah Fill In: semua lagunya ditemukan, dan semua yang bisa diisi ikut dicentang lalu berhasil disimpan.
    /// Rilis dengan lagu yang tidak dicentang, gagal disimpan, atau tidak ditemukan diperiksa lagi lain kali.
    /// </summary>
    public static bool DoneAfterFill(MbReleaseCheck check, IReadOnlySet<string> selectedPaths, IReadOnlySet<string> failedPaths) =>
        !check.TooLarge
        && check.NotFound.Count == 0
        && check.Fills.All(f => selectedPaths.Contains(f.Path) && !failedPaths.Contains(f.Path));
}
