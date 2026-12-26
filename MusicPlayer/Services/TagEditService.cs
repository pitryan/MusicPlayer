using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

/// <summary>Hasil menyimpan tag: lagu yang berhasil (data barunya) dan yang gagal beserta alasannya.</summary>
public sealed record TagSaveResult(IReadOnlyList<Track> Saved, IReadOnlyList<(string Path, string Error)> Failed);

/// <summary>
/// Menyimpan hasil editor tag: menulis ke file (lagu yang sedang diputar dilepas sebentar), membaca ulang lagunya ke
/// database (tanggal ditambahkan tetap), lalu memberi tahu tampilan lain lewat <see cref="LibraryChanged"/>.
/// Dipakai bersama lewat <see cref="App.TagEdits"/>.
/// </summary>
public sealed class TagEditService
{
    private readonly LibraryDatabase _database;
    private readonly PlaybackService _playback;
    private readonly Action<IEnumerable<string>> _invalidateCovers;
    private readonly Action _reloadLyrics;
    private readonly Func<byte[], int, Task<byte[]?>> _fitCover;

    /// <param name="invalidateCovers">Melupakan cover lagu yang artwork-nya diganti (CoverCache.Invalidate).</param>
    /// <param name="reloadLyrics">Memuat ulang lirik lagu yang sedang diputar (App.Lyrics.Retry). Keduanya berupa
    /// parameter supaya layanan ini bisa diuji tanpa tampilan WinUI.</param>
    /// <param name="fitCover">Mengecilkan cover sampai paling besar sekian byte (CoverFitter.FitAsync): null kalau tidak bisa.</param>
    public TagEditService(LibraryDatabase database, PlaybackService playback,
        Action<IEnumerable<string>> invalidateCovers, Action reloadLyrics, Func<byte[], int, Task<byte[]?>> fitCover)
    {
        _database = database;
        _playback = playback;
        _invalidateCovers = invalidateCovers;
        _reloadLyrics = reloadLyrics;
        _fitCover = fitCover;
    }

    /// <summary>Naik setiap kali isi library diubah editor; halaman yang di-cache memakainya untuk tahu kapan memuat ulang.</summary>
    public int Version { get; private set; }

    public event EventHandler? LibraryChanged;

    /// <summary>
    /// Menulis <paramref name="changes"/> (dan gambar, kalau tidak null) ke semua lagu. Satu lagu yang gagal (misalnya
    /// file read-only) tidak menghentikan lagu lainnya.
    /// </summary>
    public Task<TagSaveResult> SaveAsync(IReadOnlyList<string> paths, IReadOnlyDictionary<string, string> changes,
        IReadOnlyList<TagPicture>? pictures, bool frontCoverOnly = false) =>
        SaveEachAsync(paths.Select(p => (p, changes)).ToList(), pictures, frontCoverOnly);

    /// <summary>
    /// Seperti SaveAsync, tapi setiap lagu dengan perubahannya sendiri, misalnya judul dan nomor track dari MusicBrainz.
    /// </summary>
    /// <remarks>
    /// <paramref name="frontCoverOnly"/>: gambar yang diberikan hanya menggantikan cover depan; cover belakang, booklet,
    /// dan gambar lain di file tetap (TagEditor.Write).
    /// </remarks>
    public async Task<TagSaveResult> SaveEachAsync(IReadOnlyList<(string Path, IReadOnlyDictionary<string, string> Changes)> edits,
        IReadOnlyList<TagPicture>? pictures, bool frontCoverOnly = false)
    {
        var paths = edits.Select(e => e.Path).ToList();
        var failed = new List<(string Path, string Error)>();

        // FLAC yang metadata-nya lebih dari 4 MiB tidak bisa diputar di Windows (CoverLimits): untuk setiap FLAC, cover yang
        // terlalu besar untuk file itu disimpan sebagai JPEG yang lebih kecil (gambar yang sama), dari mana pun asalnya. Format
        // lain mendapat gambarnya apa adanya. Ruangnya dihitung per file (dibulatkan, supaya satu album cukup dikecilkan sekali);
        // file yang tidak muat gagal sendiri, tanpa menghentikan yang lain. FLAC yang sudah terlalu besar hanya dibatasi per
        // gambar: perubahan lain di sana tetap disimpan, dan lagunya diperbaiki lewat Library Health.
        var picturesFor = new Dictionary<string, IReadOnlyList<TagPicture>?>(StringComparer.OrdinalIgnoreCase);
        if (pictures is not null && pictures.Count > 0 && paths.Any(CoverLimits.IsFlac))
        {
            const long Bucket = 256 * 1024;
            var budgets = await Task.Run(() => paths.Where(CoverLimits.IsFlac).Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(p => p, p => CoverLimits.Measure(p) is { } size && size.Total <= CoverLimits.WindowsFlacMetadataLimit
                    ? CoverLimits.PictureBudget(size, frontCoverOnly) / Bucket * Bucket
                    : long.MaxValue, StringComparer.OrdinalIgnoreCase));
            var fitted = new Dictionary<long, (IReadOnlyList<TagPicture>? Pictures, string? Error)>();
            foreach (var (path, budget) in budgets)
            {
                if (!fitted.TryGetValue(budget, out var fit))
                {
                    try
                    {
                        fit = ((await CoverLimits.ShrinkToFitAsync(pictures, budget, _fitCover)) ?? pictures, null);
                    }
                    catch (InvalidDataException ex)
                    {
                        fit = (null, ex.Message);
                    }
                    fitted[budget] = fit;
                }
                picturesFor[path] = fit.Pictures;
                if (fit.Error is not null)
                    failed.Add((path, fit.Error));
            }
            edits = edits.Where(e => !failed.Any(f => string.Equals(f.Path, e.Path, StringComparison.OrdinalIgnoreCase))).ToList();
            if (edits.Count == 0)
                return new TagSaveResult([], failed);
        }

        await _playback.WithFilesReleasedAsync(paths, () => Task.Run(() =>
        {
            foreach (var (path, changes) in edits)
            {
                try
                {
                    TagEditor.Write(path, changes, picturesFor.TryGetValue(path, out var fitted) ? fitted : pictures, frontCoverOnly);
                }
                catch (Exception ex)
                {
                    lock (failed)
                        failed.Add((path, Describe(ex)));
                }
            }
        }));

        // Penulisan sudah selesai. Jangan menunggu pemindaian ulang untuk membatalkan gambar lama.
        if (pictures is not null)
            _invalidateCovers(paths.Except(failed.Select(f => f.Path), StringComparer.OrdinalIgnoreCase));

        var saved = await ReloadAsync(paths, failed);
        // Data lama lagu yang sedang diputar diambil sebelum diganti, untuk dibandingkan dengan data barunya
        var playing = _playback.CurrentTrack;
        _playback.UpdateTrackInfo(saved, artworkChanged: pictures is not null);
        if (playing is not null && LyricsNeedReload(playing, edits, saved))
            _reloadLyrics();

        if (saved.Count > 0)
            MarkLibraryChanged();
        // Lagu yang tadinya gagal diputar (misalnya karena cover-nya) dicoba lagi oleh Autoplay
        _playback.ForgetUnplayable(saved.Select(t => t.FilePath));
        return new TagSaveResult(saved, failed);
    }

    /// <summary>
    /// Menulis ulang file tanpa mengubah tag-nya, misalnya membuang padding FLAC dari Library Health. Sama seperti
    /// menyimpan tag: lagu yang sedang diputar dilepas sebentar, lalu ukuran dan stempel file barunya dibaca ke database.
    /// </summary>
    public async Task<TagSaveResult> RewriteAsync(IReadOnlyList<string> paths, Action<string> rewrite)
    {
        var failed = new List<(string Path, string Error)>();
        await _playback.WithFilesReleasedAsync(paths, () => Task.Run(() =>
        {
            foreach (string path in paths)
            {
                try
                {
                    rewrite(path);
                }
                catch (Exception ex)
                {
                    lock (failed)
                        failed.Add((path, Describe(ex)));
                }
            }
        }));

        var saved = await ReloadAsync(paths, failed);
        _playback.UpdateTrackInfo(saved);
        _playback.ForgetUnplayable(saved.Select(t => t.FilePath));
        if (saved.Count > 0)
            MarkLibraryChanged();
        return new TagSaveResult(saved, failed);
    }

    /// <summary>Data baru dibaca dari file yang sudah ditulis, jadi database sama persis dengan isi file.</summary>
    private Task<List<Track>> ReloadAsync(IReadOnlyList<string> paths, IReadOnlyList<(string Path, string Error)> failed)
    {
        var failedPaths = new HashSet<string>(failed.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        return Task.Run(() =>
        {
            // Tag yang gagal dibaca ulang (misalnya file langsung dibuka aplikasi lain) tidak disimpan, supaya data lama
            // tidak tertimpa data kosong. Stempel data lama sudah beda dengan file, jadi scan berikutnya membaca tag
            // barunya; lagu yang belum ada di database juga akan ditemukan scan berikutnya.
            var tracks = paths.Where(p => !failedPaths.Contains(p)).Select(path =>
            {
                var info = new FileInfo(path);
                var track = TagReader.Read(path, new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks), out string? error);
                return error is null ? track : null;
            }).OfType<Track>().ToList();
            _database.UpsertTracks(tracks);
            return tracks;
        });
    }

    /// <summary>
    /// Isi library berubah, dari editor ini atau dari luar (misalnya scan menemukan lagu baru): halaman yang di-cache
    /// memuat ulang isinya saat dibuka lagi.
    /// </summary>
    public void MarkLibraryChanged()
    {
        Version++;
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Lirik lagu yang sedang diputar perlu dimuat ulang: liriknya, cara baca, atau terjemahannya diedit, atau judul,
    /// artis, artis album, atau albumnya berubah. Keempatnya bahan pencarian LRCLIB dan kunci cache-nya, jadi lirik yang
    /// tidak ditemukan atau salah lagu karena tag yang salah dicari ulang dengan tag yang sudah dibetulkan. Tanpa ini
    /// lirik lama tetap tampil: LyricsController tidak memuat ulang saat data lagu yang sama diganti (lihat Refresh).
    /// </summary>
    private static bool LyricsNeedReload(Track playing,
        IReadOnlyList<(string Path, IReadOnlyDictionary<string, string> Changes)> edits, IReadOnlyList<Track> saved)
    {
        bool Same(string path) => string.Equals(path, playing.FilePath, StringComparison.OrdinalIgnoreCase);

        // Lagu yang gagal disimpan atau dibaca ulang tidak berubah di aplikasi
        if (saved.FirstOrDefault(t => Same(t.FilePath)) is not { } updated)
            return false;

        // Tag yang dibaca bersama lirik dari file (LyricsFinder.FindLocal)
        return edits.Any(e => Same(e.Path) && e.Changes.Keys.Any(k => k is "lyrics" or "lyrics_reading" or "lyrics_translation"))
            || updated.Title != playing.Title || updated.Artist != playing.Artist
            || updated.AlbumArtist != playing.AlbumArtist || updated.Album != playing.Album;
    }

    private static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "The file is read-only, or this app isn't allowed to change it.",
        IOException io when io.HResult == unchecked((int)0x80070020) => "The file is in use by another app.",
        FileNotFoundException => "The file no longer exists.",
        _ => ex.Message,
    };
}
