using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MusicPlayer.Helpers;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

/// <summary>Hasil <see cref="OrganizeRunner.ApplyAsync"/>: hasil pemindahan, atau pesan error kalau berhenti di tengah jalan.</summary>
public sealed record OrganizeRunOutcome(OrganizeResult? Result, string? Error);

/// <summary>
/// Bagian Organize Files yang dipakai bersama halaman Organize Files dan halaman MusicBrainz (pindah otomatis setelah tag
/// ditulis, seperti "Move files" di Picard): membaca library, romaji dari perangkat dan database, dan memindah file dengan
/// scan ditahan dan lagu yang diputar dilepas. Hanya dipanggil dari UI thread, kecuali yang disebut lain.
/// </summary>
public static class OrganizeRunner
{
    /// <summary>
    /// Lagu library yang file-nya ada, dengan folder library-nya dan tag album artist lengkapnya (dari file). Boleh dipanggil
    /// di thread lain.
    /// </summary>
    public static (IReadOnlyList<string> Folders, List<OrganizeTrack> Tracks) ReadLibrary(IProgress<(int, int)>? progress,
        CancellationToken cancellation)
    {
        var folders = App.Database.GetFolders();
        var normalized = folders.Select(LibraryPaths.NormalizeFolder).ToList();
        var tracks = App.Database.GetTracks();
        var result = new List<OrganizeTrack>(tracks.Count);
        for (int i = 0; i < tracks.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var track = tracks[i];
            if (LibraryFolderOf(track.FilePath, normalized) is not { } folder || !File.Exists(track.FilePath))
                continue;
            result.Add(LibraryOrganizer.WithArtistTags(OrganizeTrack.From(track, folder)));
            if (i % 20 == 0)
                progress?.Report((i + 1, tracks.Count));
        }
        return (folders, result);
    }

    /// <summary>Folder library terdalam yang berisi path ini (folder-nya sudah dirapikan dengan NormalizeFolder), atau null.</summary>
    public static string? LibraryFolderOf(string path, IEnumerable<string> normalizedFolders) =>
        normalizedFolders.Where(f => LibraryPaths.IsUnder(path, f)).OrderByDescending(f => f.Length).FirstOrDefault();

    /// <summary>
    /// Nama folder artis di setiap drive lepas yang tersambung, di folder bernama sama dengan folder library-nya
    /// (H:\Japan\…, H:\Vocaloid\…), seperti struktur yang dipakai Device sync. Drive yang tidak terbaca dilewati. Boleh
    /// dipanggil di thread lain.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ReadDeviceRomaji(IReadOnlyList<string> libraryFolders)
    {
        var names = new List<string>();
        foreach (var drive in RemovableDrives.GetDrives())
        {
            if (DeviceCopy.IsInsideLibrary(drive.Root, libraryFolders))
                continue;
            foreach (string folder in libraryFolders)
            {
                try
                {
                    string onDevice = Path.Combine(drive.Root, LibraryPaths.DisplayName(folder));
                    if (Directory.Exists(onDevice))
                        names.AddRange(Directory.EnumerateDirectories(onDevice).Select(Path.GetFileName).OfType<string>());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Drive dicabut atau tidak bisa dibaca
                }
            }
        }
        return LibraryOrganizer.RomajiFromFolderNames(names);
    }

    /// <summary>
    /// Romaji untuk <see cref="LibraryOrganizer.Plan"/>: pilihan pengguna dan hasil MusicBrainz yang tersimpan di database,
    /// nama folder di perangkat, lalu <paramref name="fallback"/> untuk artis yang belum punya hasil MusicBrainz.
    /// </summary>
    public static RomajiNames Romaji(IReadOnlyDictionary<string, ArtistRomaji> known, IReadOnlyDictionary<string, string> device,
        Func<string, string?, string?>? fallback = null)
    {
        var overrides = known.Values.Where(r => r.User is not null)
            .ToDictionary(r => r.Name, r => r.User!, StringComparer.OrdinalIgnoreCase);
        var copy = new Dictionary<string, ArtistRomaji>(known, StringComparer.OrdinalIgnoreCase);
        return new RomajiNames(overrides, (name, id) =>
            (copy.TryGetValue(name, out var row) ? row.MusicBrainz : null) ?? fallback?.Invoke(name, id))
        {
            FromDevice = device,
        };
    }

    /// <summary>Romaji yang tersimpan di database, per nama artis.</summary>
    public static Dictionary<string, ArtistRomaji> KnownRomaji() =>
        App.Database.GetArtistRomaji().ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Organize Files sebelumnya yang terputus dan belum bisa diselesaikan karena drive-nya tidak tersambung: pengguna
    /// memilih menyambungkannya dulu atau melupakannya. Null kalau pemindahan kali ini boleh berjalan, atau pesan yang
    /// menjelaskan kenapa tidak (kosong kalau pengguna memilih menunggu).
    /// </summary>
    public static async Task<string?> FinishEarlierRunAsync()
    {
        string? song;
        try
        {
            LibraryOrganizer.Recover(App.OrganizeJournalPath, App.Database);
            song = LibraryOrganizer.UnfinishedSong(App.OrganizeJournalPath);
        }
        catch (Exception ex)
        {
            return $"Couldn't finish the last Organize Files run: {ex.Message}";
        }
        if (song is null)
            return null;

        // Dialog lain masih terbuka (misalnya "Still saving"): pertanyaannya tidak bisa ditampilkan sekarang
        if (Dialogs.IsAnyOpen)
            return $"The last Organize Files run didn't finish while moving \"{song}\". Open Organize Files to finish or forget it.";
        if (!await Dialogs.ConfirmAsync(
                "Last Organize Didn't Finish",
                $"The last Organize Files run stopped while moving \"{song}\", and its drive isn't connected. Connect the drive and try again, or forget about it. If that song was already moved, the next scan adds it as a new song, without its play history.",
                "Forget It"))
            return "";
        try
        {
            LibraryOrganizer.DiscardUnfinished(App.OrganizeJournalPath, App.Database);
            return null;
        }
        catch (Exception ex)
        {
            return $"Couldn't forget the last Organize Files run: {ex.Message}";
        }
    }

    /// <summary>
    /// Memindah lagu-lagu ini dengan scan ditahan. Lagu yang sedang diputar dilepas dulu (file yang terbuka tidak bisa
    /// dipindah), antrean memakai path barunya, lalu tampilan lain (favorit, playlist, folder, lirik) ikut diperbarui. Scan
    /// tidak boleh sedang berjalan atau ditahan (<see cref="LibraryScanState"/>); periksa itu sebelum memanggil.
    /// </summary>
    public static async Task<OrganizeRunOutcome> ApplyAsync(IReadOnlyList<OrganizeMove> moves, IReadOnlyList<string> libraryFolders,
        IProgress<OrganizeProgress>? progress, CancellationToken cancellation)
    {
        OrganizeResult? result = null;
        string? error = null;
        using (LibraryScanState.Pause())
        {
            try
            {
                await App.Playback.WithFilesReleasedAsync(moves.Select(m => m.Source).ToList(), async () =>
                {
                    try
                    {
                        result = await Task.Run(() => LibraryOrganizer.Apply(moves, libraryFolders, App.Database, App.OrganizeJournalPath, progress, cancellation));
                    }
                    catch (OrganizeFailedException failed)
                    {
                        // Yang sudah pindah sebelum error: antrean memakai path barunya sebelum lagu yang dilepas dimuat lagi
                        App.Playback.MoveTracks(failed.Moved.ToDictionary(m => m.Old, m => m.New, StringComparer.OrdinalIgnoreCase));
                        throw;
                    }
                    App.Playback.MoveTracks(result.Moved.ToDictionary(m => m.Old, m => m.New, StringComparer.OrdinalIgnoreCase));
                });
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            // Setelah error, yang sudah pindah dicatat oleh LibraryOrganizer.Recover, jadi tampilan lain juga dibaca ulang.
            // File sudah pindah dan database sudah diperbarui: tampilan yang gagal diperbarui tidak mengubah hasilnya.
            try
            {
                if (error is not null || result is { Moved.Count: > 0 })
                {
                    App.Favourites.Reload();
                    App.Playlists.NotifyChanged();
                    App.TagEdits.MarkLibraryChanged();
                    App.MainWindow.RefreshFolderItems();
                }
                if (result is { Moved.Count: > 0 } && App.Playback.CurrentTrack is { } current
                    && result.Moved.Any(m => string.Equals(m.New, current.FilePath, StringComparison.OrdinalIgnoreCase)))
                    App.Lyrics.Retry();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Organize Files: refreshing views failed: {ex}");
            }
        }
        return new OrganizeRunOutcome(result, error);
    }

    /// <summary>Ringkasan hasil untuk pengguna.</summary>
    public static string Describe(OrganizeResult result)
    {
        var text = new System.Text.StringBuilder(result.Cancelled
            ? $"Stopped. {Formatters.Count(result.Moved.Count, "song")} organized; the rest stay where they are."
            : $"{Formatters.Count(result.Moved.Count, "song")} organized.");
        if (result.FoldersRemoved > 0)
            text.Append($" {Formatters.Count(result.FoldersRemoved, "empty folder")} removed.");
        if (result.Failed.Count > 0)
            text.Append($" {Formatters.Count(result.Failed.Count, "song")} couldn't be moved: {result.Failed[0].Error}");
        if (result.LyricsLeft.Count > 0)
            text.Append($" {Formatters.Count(result.LyricsLeft.Count, "lyric file")} stayed in the old folder because another file has its name.");
        if (result.Moved.Count > 0)
            text.Append(" Your device follows the next time you sync it.");
        return text.ToString();
    }

    /// <summary>Alasan sebuah lagu dilewati, untuk pengguna.</summary>
    public static string Describe(OrganizeProblem problem) => problem switch
    {
        OrganizeProblem.MissingTags => "The artist, album, or title tag is empty.",
        OrganizeProblem.SameTarget => "Another song would get the same name. Check their titles and track numbers.",
        OrganizeProblem.TargetExists => "Another file already has this name. Nothing is overwritten.",
        OrganizeProblem.LyricsExist => "A lyric file with this name already belongs to another file.",
        OrganizeProblem.PathTooLong => "The new path would be too long for Windows.",
        _ => "",
    };

    /// <summary>Path dari nama folder library-nya: "Japan\ヨルシカ\盗作\14 花に亡霊.flac".</summary>
    public static string Relative(string path, IEnumerable<string> libraryFolders)
    {
        string? folder = LibraryFolderOf(path, libraryFolders.Select(LibraryPaths.NormalizeFolder));
        return folder is null ? path : Path.Combine(LibraryPaths.DisplayName(folder), path[folder.Length..]);
    }
}
