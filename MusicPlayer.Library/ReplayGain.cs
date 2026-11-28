namespace MusicPlayer.Library;

/// <summary>Tag ReplayGain yang dipakai untuk menyamakan kerasnya lagu.</summary>
public enum ReplayGainMode
{
    /// <summary>Sampel tidak diubah (bit-perfect).</summary>
    Off,

    /// <summary>Setiap lagu disamakan kerasnya (REPLAYGAIN_TRACK_GAIN).</summary>
    Track,

    /// <summary>
    /// Satu album memakai satu gain (REPLAYGAIN_ALBUM_GAIN), jadi lagu pelan di album tetap lebih pelan dari lagu kerasnya.
    /// Lagu tanpa album gain memakai track gain-nya.
    /// </summary>
    Album,
}

/// <summary>Isi tag ReplayGain sebuah file. Gain dalam dB, peak sebagai amplitudo (1.0 = skala penuh). Null kalau tidak ada.</summary>
public sealed record ReplayGainTags(double? TrackGain, double? TrackPeak, double? AlbumGain, double? AlbumPeak)
{
    public static readonly ReplayGainTags None = new(null, null, null, null);
}

/// <summary>Gain yang dipakai untuk satu lagu: dB dari tag, faktor pengali sampelnya, dan dari tag mana.</summary>
public sealed record ReplayGainChoice(double GainDb, float Factor, bool FromAlbum, bool LimitedByPeak);

/// <summary>Membaca tag ReplayGain dan menghitung gain yang dipakai untuk sebuah lagu.</summary>
public static class ReplayGain
{
    /// <summary>
    /// Batas gain positif, supaya tag yang aneh (misalnya +40 dB) tidak membuat lagu tiba-tiba sangat keras. Lagu yang memang
    /// pelan biasanya butuh beberapa dB saja.
    /// </summary>
    public const double MaxGainDb = 15;

    /// <summary>
    /// Membaca REPLAYGAIN_TRACK_GAIN/PEAK dan REPLAYGAIN_ALBUM_GAIN/PEAK dengan TagLib#: Vorbis comment (FLAC/Ogg), TXXX (MP3,
    /// WAV), dan "----:com.apple.iTunes:replaygain_*" (M4A). Tidak pernah gagal: file yang tidak bisa dibaca dianggap tanpa tag.
    /// </summary>
    public static ReplayGainTags Read(string filePath)
    {
        try
        {
            using var file = TagLib.File.Create(filePath);
            var tag = file.Tag;
            return new ReplayGainTags(
                Finite(tag.ReplayGainTrackGain),
                Positive(tag.ReplayGainTrackPeak),
                Finite(tag.ReplayGainAlbumGain),
                Positive(tag.ReplayGainAlbumPeak));
        }
        catch (Exception)
        {
            return ReplayGainTags.None;
        }
    }

    /// <summary>
    /// Gain untuk <paramref name="mode"/>, atau null kalau mode-nya Off atau lagu tidak punya tag yang sesuai (sampelnya tidak
    /// diubah). Gain dibatasi oleh peak, supaya sampel terkeras tidak melewati skala penuh (clipping), dan oleh
    /// <see cref="MaxGainDb"/>.
    /// </summary>
    public static ReplayGainChoice? Choose(ReplayGainTags tags, ReplayGainMode mode)
    {
        (double? gain, double? peak, bool fromAlbum) = mode switch
        {
            // Tanpa album peak, peak lagu ini sendiri tetap mencegah clipping
            ReplayGainMode.Album when tags.AlbumGain is not null => (tags.AlbumGain, tags.AlbumPeak ?? tags.TrackPeak, true),
            ReplayGainMode.Album or ReplayGainMode.Track => (tags.TrackGain, tags.TrackPeak, false),
            _ => ((double?)null, (double?)null, false),
        };
        if (gain is not { } db)
            return null;

        db = Math.Min(db, MaxGainDb);
        double factor = Math.Pow(10, db / 20);
        bool limited = false;
        if (peak is { } p && factor * p > 1)
        {
            factor = 1 / p;
            limited = true;
        }
        return new ReplayGainChoice(db, (float)factor, fromAlbum, limited);
    }

    /// <summary>Faktor pengali sampel untuk sebuah file: 1 kalau mode-nya Off atau tidak ada tag yang sesuai.</summary>
    public static float FactorFor(string filePath, ReplayGainMode mode) =>
        mode == ReplayGainMode.Off ? 1f : Choose(Read(filePath), mode)?.Factor ?? 1f;

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;

    private static double? Positive(double value) => double.IsFinite(value) && value > 0 ? value : null;
}
