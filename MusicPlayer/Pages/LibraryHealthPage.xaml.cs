using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Controls;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;
using MusicPlayer.ViewModels;

namespace MusicPlayer.Pages;

/// <summary>
/// Library Health: memeriksa folder musik setiap kali halaman dibuka, lalu menampilkan lima bagian yang bisa diperbaiki
/// atau dibersihkan masing-masing (lihat <see cref="LibraryHealth"/>). Bagian keenam, credits dan genre yang kosong, baru
/// diperiksa saat tombolnya ditekan, karena butuh MusicBrainz (lihat <see cref="MusicBrainzGaps"/>). Selama file ditulis,
/// halaman tidak bisa ditinggalkan dan jendela tidak bisa ditutup (IsSaving), seperti di editor tag.
/// </summary>
public sealed partial class LibraryHealthPage : Page, IUnsavedChanges
{
    private CancellationTokenSource? _scanCts;
    private IReadOnlyList<string> _folders = [];
    private bool _busy;

    // Halaman sudah ditinggalkan: pemeriksaan MusicBrainz yang dibatalkan tidak perlu menampilkan apa-apa lagi
    private bool _leaving;

    public LibraryHealthPage()
    {
        InitializeComponent();
        LargeCoversSection.ActionClick += LargeCovers_ActionClick;
        PaddingSection.ActionClick += Padding_ActionClick;
        ImagesSection.ActionClick += Images_ActionClick;
        LyricsSection.ActionClick += Lyrics_ActionClick;
        LeftoversSection.ActionClick += Leftovers_ActionClick;
        CreditsSection.ActionClick += Credits_ActionClick;
        CreditsSection.SecondaryActionClick += CreditsRest_Click;
        SetCreditsState(CreditsState.Idle);
    }

    public bool HasUnsavedChanges => false;

    public bool IsSaving => _busy;

    // Pekerjaan terakhir selesai dengan file yang gagal: jendela yang ditutup selama "Still saving" tetap terbuka
    public bool HasUnseenFailures { get; private set; }

    // Bagian yang diisi scan folder musik
    private IEnumerable<HealthSection> ScanSections => [LargeCoversSection, PaddingSection, ImagesSection, LyricsSection, LeftoversSection];

    private IEnumerable<HealthSection> Sections => ScanSections.Append(CreditsSection);

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ = ScanAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _leaving = true;
        HasUnseenFailures = false;
        _scanCts?.Cancel();
        _creditsCts?.Cancel();
    }

    private void Scan_Click(object sender, RoutedEventArgs e)
    {
        foreach (var section in ScanSections)
            section.ShowStatus("");
        _ = ScanAsync();
    }

    private async Task ScanAsync()
    {
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        _folders = App.Database.GetFolders();
        SetScanning(true);
        try
        {
            var folders = _folders;
            var report = await Task.Run(() => LibraryHealth.Scan(folders, cts.Token), cts.Token);
            Show(report);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (_scanCts == cts)
                SetScanning(false);
        }
    }

    private void SetScanning(bool scanning)
    {
        ScanRing.IsActive = scanning;
        ScanRing.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        ScanText.Text = scanning ? "Scanning your music folders…" : ScanText.Text;
        ScanButton.IsEnabled = !scanning && !_busy;
    }

    private void Show(HealthReport report)
    {
        LargeCoversSection.Show(report.LargeCovers.Select(c =>
                new HealthRow(c, Path.GetFileName(c.Path), FolderText(c.Path),
                    c.PaddingOnly ? $"Empty space {Formatters.FileSize(c.Size.Padding)}" : $"Cover art {Formatters.FileSize(c.Size.Pictures)}")).ToList(),
            Formatters.Count(report.LargeCovers.Count, "song"),
            "Every song can play");
        PaddingSection.Show(report.Padding.Select(p =>
                new HealthRow(p, Path.GetFileName(p.Path), FolderText(p.Path), Formatters.FileSize(p.Bytes))).ToList(),
            $"{Formatters.Count(report.Padding.Count, "song")} · {Formatters.FileSize(report.Padding.Sum(p => p.Bytes))}",
            "Nothing to clean up");
        ImagesSection.Show(FileRows(report.SpareImages),
            $"{Formatters.Count(report.SpareImages.Count, "image")} · {Formatters.FileSize(report.SpareImages.Sum(i => i.Bytes))}",
            "Nothing to clean up");
        LyricsSection.Show(report.LyricFiles.Select(l => new HealthRow(l,
                l.RenameTo is { } target ? $"{Path.GetFileName(l.Path)}  →  {Path.GetFileName(target)}" : Path.GetFileName(l.Path),
                FolderText(l.Path),
                l.RenameTo is null ? "No matching song" : "Rename")).ToList(),
            Formatters.Count(report.LyricFiles.Count, "file"),
            "Every lyric file matches a song");
        LeftoversSection.Show(FileRows(report.Leftovers),
            $"{Formatters.Count(report.Leftovers.Count, "file")} · {Formatters.FileSize(report.Leftovers.Sum(l => l.Bytes))}",
            "Nothing to clean up");

        // Bagian credits dan genre tidak ikut: isinya baru diketahui setelah diperiksa di MusicBrainz
        bool clean = report.LargeCovers.Count + report.Padding.Count + report.SpareImages.Count + report.LyricFiles.Count
                     + report.Leftovers.Count == 0;
        ScanText.Text = clean ? "No files to fix or clean up." : "";
    }

    private List<HealthRow> FileRows(IReadOnlyList<SpareFileItem> items) =>
        items.Select(i => new HealthRow(i, Path.GetFileName(i.Path), FolderText(i.Path), Formatters.FileSize(i.Bytes))).ToList();

    /// <summary>Folder file itu, dimulai dari nama folder library-nya: "Japan\LiSA\oath sign".</summary>
    private string FolderText(string path)
    {
        string folder = Path.GetDirectoryName(path) ?? "";
        string? root = _folders
            .Select(f => Path.TrimEndingDirectorySeparator(f))
            .Where(f => folder.Equals(f, StringComparison.OrdinalIgnoreCase)
                        || folder.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .MaxBy(f => f.Length);
        if (root is null)
            return folder;
        string relative = Path.GetRelativePath(root, folder);
        return relative == "." ? Path.GetFileName(root) : Path.Combine(Path.GetFileName(root), relative);
    }

    // ── Pembersihan ──────────────────────────────────────────

    /// <summary>
    /// Selama satu bagian menulis file, tombol semua bagian dimatikan, kecuali Stop di pemeriksaan MusicBrainz: pemeriksaan
    /// itu hanya membaca, dan Fill In membaca ulang setiap file tepat sebelum menulisnya.
    /// </summary>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (busy)
            HasUnseenFailures = false;
        foreach (var section in ScanSections)
            section.IsBusy = busy;
        CreditsSection.IsBusy = busy && _creditsState != CreditsState.Checking;
        ScanButton.IsEnabled = !busy && !ScanRing.IsActive;
    }

    /// <summary>
    /// Memperbaiki lagu yang tidak bisa diputar karena metadata-nya terlalu besar. Kalau membuang padding sudah cukup, hanya
    /// itu yang dilakukan (gambar tidak berubah). Kalau tidak, semua gambar di file ditulis ulang lewat editor tag, yang
    /// mengecilkan seperlunya (semua gambar besar dengan perbandingan yang sama, CoverLimits.FitForRepairAsync) supaya muat;
    /// jenis, deskripsi, urutan, dan tag lain tetap. Setelah itu
    /// setiap lagu diukur lagi: yang masih terlalu besar dilaporkan.
    /// </summary>
    private async void LargeCovers_ActionClick(object? sender, EventArgs e)
    {
        var items = LargeCoversSection.SelectedRows.Select(r => (LargeCoverItem)r.Item).ToList();
        int paddingOnly = items.Count(i => i.PaddingOnly);
        var parts = new List<string>();
        if (items.Count > paddingOnly)
            parts.Add($"The cover art in {Formatters.Count(items.Count - paddingOnly, "song")} will be saved again as a smaller JPEG: the same picture, only as small as needed.");
        if (paddingOnly > 0)
            parts.Add($"{Formatters.Count(paddingOnly, "song")} only need their empty space removed; their cover art stays as it is.");
        parts.Add("The audio and the other tags stay as they are.");
        if (items.Count == 0 || !await Dialogs.ConfirmAsync("Make These Songs Playable?", string.Join(" ", parts), "Fix"))
            return;

        SetBusy(true);
        var failed = new List<(string Path, string Error)>();
        int fixedCount = 0;
        for (int i = 0; i < items.Count; i++)
        {
            string path = items[i].Path;
            LargeCoversSection.ShowStatus($"Fixing {i + 1} of {items.Count}…");
            try
            {
                TagSaveResult result;
                if (await Task.Run(() => CoverLimits.TooLargeToPlay(path)) is not { } size)
                    result = new TagSaveResult([], []); // sudah bisa diputar (diperbaiki di tempat lain sementara itu)
                else if (CoverLimits.FitsWithoutPadding(size))
                    result = await App.TagEdits.RewriteAsync([path], LibraryHealth.RemovePadding);
                else if (await Task.Run(() => CoverLimits.FitForRepairAsync(path, CoverFitter.FitAsync)) is { } fitted)
                    // Dikecilkan di sini dengan ruang file itu sendiri (TagEditService hanya membatasi per gambar untuk lagu
                    // yang sudah terlalu besar), lalu ditulis sebagai daftar gambar lengkap
                    result = await App.TagEdits.SaveAsync([path], new Dictionary<string, string>(), fitted);
                else
                    result = new TagSaveResult([], [(path, "its cover art couldn't be made smaller")]);

                if (result.Failed.Count > 0)
                    failed.AddRange(result.Failed);
                else if (await Task.Run(() => CoverLimits.TooLargeToPlay(path)) is not null)
                    failed.Add((path, "it's still too large for Windows to play"));
                else
                    fixedCount++;
            }
            catch (Exception ex)
            {
                failed.Add((path, ex.Message));
            }
        }
        await FinishAsync(LargeCoversSection, fixedCount > 0 ? $"{Formatters.Count(fixedCount, "song")} can play again." : "", failed);
    }

    private async void Padding_ActionClick(object? sender, EventArgs e)
    {
        var items = PaddingSection.SelectedRows.Select(r => (PaddingItem)r.Item).ToList();
        string size = Formatters.FileSize(items.Sum(i => i.Bytes));
        if (items.Count == 0 || !await Dialogs.ConfirmAsync("Remove Empty Space?",
                $"{Formatters.Count(items.Count, "FLAC file")} will be rewritten without their empty space, saving {size}. "
                + "The audio, tags, and artwork stay exactly the same: each new copy is compared with the original before it replaces it.",
                "Remove"))
            return;

        SetBusy(true);
        int started = 0;
        IProgress<int> progress = new Progress<int>(n => PaddingSection.ShowStatus($"Cleaning {n} of {items.Count}…"));
        var result = await App.TagEdits.RewriteAsync(items.Select(i => i.Path).ToList(), path =>
        {
            progress.Report(Interlocked.Increment(ref started));
            LibraryHealth.RemovePadding(path);
        });

        var failed = result.Failed.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cleaned = items.Where(i => !failed.Contains(i.Path)).ToList();
        string status = cleaned.Count > 0
            ? $"Removed {Formatters.FileSize(cleaned.Sum(i => i.Bytes))} from {Formatters.Count(cleaned.Count, "song")}."
            : "";
        await FinishAsync(PaddingSection, status, result.Failed);
    }

    private async void Images_ActionClick(object? sender, EventArgs e)
    {
        var items = ImagesSection.SelectedRows.Select(r => (SpareFileItem)r.Item).ToList();
        if (items.Count == 0 || !await Dialogs.ConfirmAsync("Move to Recycle Bin?",
                $"{Formatters.Count(items.Count, "image")} ({Formatters.FileSize(items.Sum(i => i.Bytes))}) will be moved to the Recycle Bin. "
                + "Your songs keep their embedded artwork. You can restore the images from the Recycle Bin.",
                "Move"))
            return;

        SetBusy(true);
        var failed = await Task.Run(() => Each(items, i => i.Path, i => RecycleBin.Send(i.Path)));
        await FinishAsync(ImagesSection, Moved(items.Count - failed.Count, "image"), failed);
    }

    private async void Lyrics_ActionClick(object? sender, EventArgs e)
    {
        var items = LyricsSection.SelectedRows.Select(r => (LyricFileItem)r.Item).ToList();
        int renames = items.Count(i => i.RenameTo is not null);
        int orphans = items.Count - renames;
        var parts = new List<string>();
        if (renames > 0)
            parts.Add($"{Formatters.Count(renames, "lyric file")} will be renamed to match their songs, so their lyrics show up.");
        if (orphans > 0)
            parts.Add($"{Formatters.Count(orphans, "lyric file")} without a song will be moved to the Recycle Bin.");
        if (items.Count == 0 || !await Dialogs.ConfirmAsync("Fix Lyric Files?", string.Join(" ", parts), "Fix"))
            return;

        SetBusy(true);
        var failed = await Task.Run(() => Each(items, i => i.Path, i => LibraryHealth.FixLyricFile(i, RecycleBin.Send)));

        // Lirik lagu yang sedang diputar mungkin baru saja tersambung
        if (App.Playback.CurrentTrack is { } playing
            && items.Any(i => i.RenameTo is { } target
                              && string.Equals(target, Path.ChangeExtension(playing.FilePath, ".lrc"), StringComparison.OrdinalIgnoreCase)))
            App.Lyrics.Retry();

        var done = items.Where(i => failed.All(f => !string.Equals(f.Path, i.Path, StringComparison.OrdinalIgnoreCase))).ToList();
        var status = new List<string>();
        if (done.Count(i => i.RenameTo is not null) is > 0 and var renamed)
            status.Add($"Renamed {Formatters.Count(renamed, "lyric file")}.");
        if (done.Count(i => i.RenameTo is null) is > 0 and var moved)
            status.Add(Moved(moved, "lyric file"));
        await FinishAsync(LyricsSection, string.Join(" ", status), failed);
    }

    private async void Leftovers_ActionClick(object? sender, EventArgs e)
    {
        var items = LeftoversSection.SelectedRows.Select(r => (SpareFileItem)r.Item).ToList();
        if (items.Count == 0 || !await Dialogs.ConfirmAsync("Move to Recycle Bin?",
                $"{Formatters.Count(items.Count, "file")} ({Formatters.FileSize(items.Sum(i => i.Bytes))}) will be moved to the Recycle Bin.",
                "Move"))
            return;

        SetBusy(true);
        var failed = await Task.Run(() => Each(items, i => i.Path, i => RecycleBin.Send(i.Path)));
        await FinishAsync(LeftoversSection, Moved(items.Count - failed.Count, "file"), failed);
    }

    private static string Moved(int count, string noun) =>
        count > 0 ? $"Moved {Formatters.Count(count, noun)} to the Recycle Bin." : "";

    /// <summary>Satu file yang gagal tidak menghentikan file lainnya.</summary>
    private static List<(string Path, string Error)> Each<T>(IEnumerable<T> items, Func<T, string> pathOf, Action<T> act)
    {
        var failed = new List<(string Path, string Error)>();
        foreach (var item in items)
        {
            try
            {
                act(item);
            }
            catch (Exception ex)
            {
                failed.Add((pathOf(item), ex.Message));
            }
        }
        return failed;
    }

    /// <summary>
    /// Hasilnya ditulis di bagian itu (sebelum halaman bisa ditinggalkan, supaya terbaca), lalu folder musik diperiksa ulang.
    /// <paramref name="problems"/>: masalah yang bukan milik satu file, ditulis setelah daftar file yang gagal.
    /// </summary>
    private async Task FinishAsync(HealthSection section, string done, IReadOnlyList<(string Path, string Error)> failed,
        string failedText = "Couldn't clean", IReadOnlyList<string>? problems = null)
    {
        string status = done;
        if (failed.Count > 0)
            status = $"{done} {failedText} {Formatters.Count(failed.Count, "file")}: "
                     + string.Join("; ", failed.Select(f => $"{Path.GetFileName(f.Path)} ({f.Error})")) + ".";
        if (problems is { Count: > 0 })
            status = $"{status} {string.Join(" ", problems)}";
        section.ShowStatus(status.Trim());
        HasUnseenFailures = failed.Count > 0 || problems is { Count: > 0 };
        SetBusy(false);
        await ScanAsync();
    }

    // ── Credits dan genre dari MusicBrainz ───────────────────

    private enum CreditsState
    {
        Idle,     // tombol "Check MusicBrainz"
        Checking, // tombol "Stop"
        Results,  // daftar lagu yang bisa diisi, tombol "Fill In"
    }

    /// <summary>
    /// Rilis MusicBrainz yang sudah dicari tapi belum selesai (ada yang bisa diisi), paling lama <see cref="KeepFetchedFor"/>:
    /// pemeriksaan yang dihentikan, atau yang ditinggalkan karena pindah halaman, tidak perlu mencarinya lagi. Setelah itu
    /// dicari lagi, supaya perubahan di musicbrainz.org (misalnya komposer yang baru ditambahkan) ikut terbaca.
    /// </summary>
    private static readonly Dictionary<string, (MbRelease Release, DateTime FetchedUtc)> FetchedReleases = new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan KeepFetchedFor = TimeSpan.FromHours(1);

    // Batas memori: satu rilis lengkap dengan relasi dan alias artisnya bisa beberapa ratus KB
    private const int MaxFetchedReleases = 200;

    // Klik kedua dari double-click pada tombol yang baru berganti peran (misalnya "Check MusicBrainz" menjadi "Stop") diabaikan
    private static readonly TimeSpan DoubleClickTime = TimeSpan.FromMilliseconds(500);

    // MusicBrainz tidak menjawab beberapa album berturut-turut: pemeriksaan berhenti, sisanya dicoba lain kali
    private const int FailuresInARowToStop = 3;

    private CreditsState _creditsState;
    private CancellationTokenSource? _creditsCts;
    private long _creditsStateChangedAt;

    // Rilis dari pemeriksaan terakhir yang belum selesai: ada lagu yang bisa diisi, lagu yang tidak ditemukan, atau terlalu besar
    private List<MbReleaseCheck> _creditChecks = [];

    // Lagu library dari pemeriksaan terakhir, untuk nama albumnya di keterangan
    private Dictionary<string, Track> _tracksByPath = new(StringComparer.OrdinalIgnoreCase);

    private void SetCreditsState(CreditsState state, bool canCheckRest = false)
    {
        if (state != _creditsState)
            _creditsStateChangedAt = Environment.TickCount64;
        _creditsState = state;
        CreditsSection.ActionText = state switch
        {
            CreditsState.Checking => "Stop",
            CreditsState.Results => "Fill In",
            _ => "Check MusicBrainz",
        };
        CreditsSection.RequiresSelection = state == CreditsState.Results;
        CreditsSection.SecondaryActionText = state == CreditsState.Results && canCheckRest ? "Check the Rest" : "";
        CreditsSection.IsBusy = _busy && state != CreditsState.Checking;
    }

    // Tombolnya baru saja berganti peran: klik ini klik kedua dari double-click (atau Enter yang ditekan dua kali)
    private bool JustChanged => Environment.TickCount64 - _creditsStateChangedAt < DoubleClickTime.TotalMilliseconds;

    private async void Credits_ActionClick(object? sender, EventArgs e)
    {
        if (JustChanged)
            return;
        switch (_creditsState)
        {
            case CreditsState.Checking:
                // Lagu dari album yang sudah diperiksa tetap ditampilkan
                _creditsCts?.Cancel();
                break;
            case CreditsState.Results:
                await FillCreditsAsync();
                break;
            default:
                await CheckCreditsAsync();
                break;
        }
    }

    // Setelah pemeriksaan terhenti: album yang sudah dicari diingat, jadi yang dicari lagi hanya sisanya
    private async void CreditsRest_Click(object? sender, EventArgs e)
    {
        if (_creditsState == CreditsState.Results && !JustChanged)
            await CheckCreditsAsync();
    }

    /// <summary>
    /// Membaca tag semua lagu, lalu mencari setiap rilis MusicBrainz yang lagunya punya credit atau genre kosong (satu
    /// permintaan per rilis, sekitar satu per detik). Rilis yang tidak menyisakan apa pun dicatat langsung, jadi tetap
    /// dilewati lain kali walaupun pemeriksaannya dihentikan. Album yang gagal dicari (MusicBrainz sibuk) dilewati dan dicoba
    /// lagi lain kali; pemeriksaan berhenti kalau tidak tersambung sama sekali, atau kalau beberapa album berturut-turut gagal.
    /// Genre hanya diisi kalau "Save genres from MusicBrainz" di halaman MusicBrainz menyala.
    /// </summary>
    private async Task CheckCreditsAsync()
    {
        var cts = _creditsCts = new CancellationTokenSource();
        var token = cts.Token;
        _creditChecks = [];
        SetCreditsState(CreditsState.Checking);
        CreditsSection.Show([], "", "");
        CreditsSection.ShowStatus("Reading your songs' tags…");
        ForgetOldReleases();

        bool english = AppSettings.Get(MusicBrainzPage.EnglishNamesSetting, true);
        bool genres = AppSettings.Get(MusicBrainzPage.GenresSetting, true);
        var unfinished = new List<MbReleaseCheck>();
        var progress = new CreditsProgress();
        MbLibraryRead? read = null;
        try
        {
            var tracks = await Task.Run(() => App.Database.GetTracks(), token);
            _tracksByPath = tracks.GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var paths = tracks.Select(t => t.FilePath).ToList();
            IProgress<int> reading = new Progress<int>(n =>
            {
                if (!token.IsCancellationRequested)
                    CreditsSection.ShowStatus($"Reading tags {n} of {paths.Count}…");
            });
            read = await Task.Run(() => MusicBrainzGaps.ReadAll(paths, reading, token, genres), token);
            var remembered = await Task.Run(() => App.Database.GetMusicBrainzChecks(), token);
            var now = DateTime.UtcNow;
            var due = MusicBrainzGaps.Due(read.Songs, remembered, now);
            progress.Albums = due.Count;
            progress.Recent = read.Songs.Where(s => s.CanFill).GroupBy(s => s.ReleaseId, StringComparer.OrdinalIgnoreCase)
                .Count(g => MusicBrainzGaps.RecentlyChecked(g.Key, g, remembered, now));

            var timer = System.Diagnostics.Stopwatch.StartNew();
            int fetched = 0, failuresInARow = 0;
            for (int i = 0; i < due.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var release = due[i];
                int toFetch = due.Skip(i).Count(g => !FetchedReleases.ContainsKey(g.Key));
                CreditsSection.ShowStatus($"Checking album {i + 1} of {due.Count} on MusicBrainz… "
                                          + TimeLeft(toFetch, fetched > 0 ? timer.Elapsed / fetched : TimeSpan.Zero));
                MbReleaseCheck check;
                try
                {
                    MbRelease found;
                    if (FetchedReleases.TryGetValue(release.Key, out var cached))
                    {
                        found = cached.Release;
                    }
                    else
                    {
                        found = await App.MusicBrainz.GetReleaseAsync(release.Key, token);
                        fetched++;
                    }
                    check = MusicBrainzGaps.Check(found, release.Key, release, english);
                    if (check.Done)
                        FetchedReleases.Remove(release.Key);
                    else if (!FetchedReleases.ContainsKey(release.Key))
                        RememberRelease(release.Key, found);
                    failuresInARow = 0;
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    // Rilisnya sudah tidak ada di MusicBrainz (dihapus): lagunya perlu diberi tag lagi dari rilis lain
                    check = new MbReleaseCheck(release.Key, [], release.ToList());
                    failuresInARow = 0;
                }
                catch (Exception ex) when (!token.IsCancellationRequested && !NoConnection(ex)
                                           && ex is HttpRequestException or TaskCanceledException or JsonException or IOException or InvalidDataException)
                {
                    // MusicBrainz sibuk atau lambat (sudah dicoba ulang di MusicBrainzClient), atau jawabannya terputus di
                    // tengah jalan: album ini dicoba lagi lain kali
                    progress.Skipped++;
                    if (++failuresInARow >= FailuresInARowToStop)
                    {
                        progress.Problem = $"MusicBrainz isn't answering right now ({ex.Message}). Try the rest again later.";
                        break;
                    }
                    continue;
                }

                progress.Checked++;
                if (check.Done)
                    await Task.Run(() => App.Database.SaveMusicBrainzChecks([(check.ReleaseId, check.Songs)], DateTime.UtcNow));
                else
                    unfinished.Add(check);
            }
        }
        // Stop yang datang bersamaan dengan jawaban gagal dari MusicBrainz juga berarti dihentikan
        catch (Exception) when (token.IsCancellationRequested)
        {
            if (_leaving)
                return;
            progress.Problem = progress.Albums > 0
                ? $"Stopped after {progress.Checked} of {Formatters.Count(progress.Albums, "album")}."
                : "Stopped.";
        }
        catch (HttpRequestException ex) when (NoConnection(ex))
        {
            // Tidak tersambung sama sekali: album berikutnya juga tidak akan bisa
            progress.Problem = $"Couldn't reach MusicBrainz ({ex.Message}). Check your internet connection, then try again.";
        }
        catch (Exception ex)
        {
            progress.Problem = $"The check stopped: {ex.Message}";
        }
        finally
        {
            if (_creditsCts == cts)
                _creditsCts = null;
            cts.Dispose();
        }

        ShowCreditResults(unfinished, read, progress, genres);
    }

    /// <summary>Tidak tersambung ke MusicBrainz sama sekali (nama tidak ditemukan, koneksi ditolak), bukan jawaban yang terputus.</summary>
    private static bool NoConnection(Exception ex) => ex is HttpRequestException
    {
        StatusCode: null,
        HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError,
    };

    private static void ForgetOldReleases()
    {
        var now = DateTime.UtcNow;
        foreach (string id in FetchedReleases.Where(r => now - r.Value.FetchedUtc > KeepFetchedFor).Select(r => r.Key).ToList())
            FetchedReleases.Remove(id);
    }

    private static void RememberRelease(string id, MbRelease release)
    {
        FetchedReleases[id] = (release, DateTime.UtcNow);
        while (FetchedReleases.Count > MaxFetchedReleases)
            FetchedReleases.Remove(FetchedReleases.MinBy(r => r.Value.FetchedUtc).Key);
    }

    /// <summary>Hitungan satu pemeriksaan, untuk keterangan di bawah daftarnya.</summary>
    private sealed class CreditsProgress
    {
        public int Albums;   // album yang perlu dicari
        public int Checked;  // yang sudah dicari
        public int Skipped;  // yang gagal dicari (MusicBrainz sibuk)
        public int Recent;   // yang dilewati karena sudah diperiksa belum lama ini
        public string? Problem;

        public bool Incomplete => Problem is not null || Skipped > 0;
    }

    private void ShowCreditResults(List<MbReleaseCheck> unfinished, MbLibraryRead? read, CreditsProgress progress, bool genres)
    {
        _creditChecks = unfinished;
        var fills = unfinished.SelectMany(c => c.Fills).OrderBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase).ToList();
        CreditsSection.Show(fills.Select(f => new HealthRow(f, Path.GetFileName(f.Path), FolderText(f.Path), FieldsText(f.Labels))
            {
                ToolTip = f.Summary,
            }).ToList(),
            Formatters.Count(fills.Count, "song"),
            progress.Problem is null && read is not null && !NothingReadable(read) ? "Nothing to fill in" : "");
        SetCreditsState(fills.Count > 0 ? CreditsState.Results : CreditsState.Idle, canCheckRest: progress.Incomplete);
        CreditsSection.ShowStatus(string.Join(" ", CreditNotes(unfinished, read, progress, fills.Count > 0, genres)));
    }

    // Tidak ada lagu yang terbaca sama sekali, misalnya hard disk musiknya sedang tidak terpasang
    private static bool NothingReadable(MbLibraryRead read) => read is { Songs.Count: 0, NotTagged.Count: 0, Unreadable.Count: > 0 };

    private List<string> CreditNotes(List<MbReleaseCheck> unfinished, MbLibraryRead? read, CreditsProgress progress, bool hasRows,
        bool genres)
    {
        const string Retag = "right-click the album → Get Album Info… → MusicBrainz…";
        var notes = new List<string>();
        if (progress.Problem is not null)
            notes.Add(progress.Problem + (hasRows ? " Fill In what was found, or press Check the Rest to continue." : ""));
        else if (progress.Albums > 0)
            notes.Add($"Checked {Formatters.Count(progress.Checked, "album")} on MusicBrainz.");
        else if (read is not null && NothingReadable(read))
            notes.Add("Your songs couldn't be read. Check that your music drive or folder is available, then try again.");
        else if (read is { Songs.Count: 0, Unreadable.Count: 0 })
            notes.Add("None of your songs are tagged from MusicBrainz yet.");
        else if (read is { Songs.Count: 0 })
            notes.Add("None of the songs that could be read are tagged from MusicBrainz.");
        else if (read is not null && progress.Recent == 0)
            notes.Add("Your songs from MusicBrainz have every credit and genre that can be filled in.");

        if (read is null)
            return notes;
        if (progress.Skipped > 0)
            notes.Add($"{Formatters.Count(progress.Skipped, "album")} couldn't be checked because MusicBrainz was busy; "
                      + (progress.Problem is null && hasRows ? "press Check the Rest to try again." : "check again later."));
        if (progress.Recent > 0)
            notes.Add($"{Formatters.Count(progress.Recent, "album")} checked in the last 90 days {(progress.Recent == 1 ? "was" : "were")} skipped.");
        if (unfinished.Count(c => c.TooLarge) is > 0 and var large)
            notes.Add($"{Formatters.Count(large, "album")} {(large == 1 ? "is" : "are")} too large for MusicBrainz to send {(large == 1 ? "its" : "their")} credits.");
        if (unfinished.SelectMany(c => c.NotFound).Select(s => s.Path).ToList() is { Count: > 0 } notFound)
        {
            bool one = notFound.Count == 1;
            notes.Add($"{SongsIn(notFound)} {(one ? "wasn't" : "weren't")} found on {(one ? "its" : "their")} MusicBrainz release anymore. "
                      + $"To fix that, tag {(one ? "it" : "them")} again: {Retag}.");
        }
        if (read.NotTagged.Count > 0)
        {
            bool one = read.NotTagged.Count == 1;
            notes.Add($"{SongsIn(read.NotTagged)} {(one ? "isn't" : "aren't")} tagged from MusicBrainz, so {(one ? "it wasn't" : "they weren't")} checked. "
                      + $"To include {(one ? "it" : "them")}, {Retag}.");
        }
        if (!genres)
            notes.Add("Genres are left out because \"Save genres from MusicBrainz\" is off on the MusicBrainz page.");

        var problems = read.Songs.Where(s => s.HasGaps && s.Problem != MbSongProblem.None).GroupBy(s => s.Problem)
            .ToDictionary(g => g.Key, g => g.Count());
        var kept = new List<string>();
        if (problems.GetValueOrDefault(MbSongProblem.DamagedTag) is > 0 and var damaged)
            kept.Add($"{Formatters.Count(damaged, "song")} whose ID3 tags are partly damaged, so saving would lose part of them");
        if (problems.GetValueOrDefault(MbSongProblem.OldId3Tag) is > 0 and var oldId3)
            kept.Add($"{Formatters.Count(oldId3, "song")} with older ID3v2.3 tags, whose credits could be lost");
        if (problems.GetValueOrDefault(MbSongProblem.ReadOnly) is > 0 and var readOnly)
            kept.Add($"{Formatters.Count(readOnly, "read-only song")}");
        if (problems.GetValueOrDefault(MbSongProblem.NearSizeLimit) is > 0 and var nearLimit)
            kept.Add($"{Formatters.Count(nearLimit, "FLAC")} whose tags are almost at the 4 MB that Windows can play");
        if (kept.Count > 0)
            notes.Add($"Left as they are: {string.Join("; ", kept)}.");
        if (read.Unreadable.Count > 0)
            notes.Add($"{Formatters.Count(read.Unreadable.Count, "song")} couldn't be read.");
        return notes;
    }

    /// <summary>"152 songs in 14 albums (Album A, Album B, Album C, and 11 more)".</summary>
    private string SongsIn(IReadOnlyCollection<string> paths)
    {
        var albums = paths
            .Select(p => _tracksByPath.TryGetValue(p, out var track) && !string.IsNullOrWhiteSpace(track.Album)
                ? track.Album!
                : Path.GetFileName(Path.GetDirectoryName(p)) ?? "")
            .Where(a => a.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        string songs = Formatters.Count(paths.Count, "song");
        if (albums.Count == 0)
            return songs;
        string names = albums.Count <= 3
            ? string.Join(", ", albums)
            : $"{string.Join(", ", albums.Take(3))}, and {albums.Count - 3} more";
        return $"{songs} in {Formatters.Count(albums.Count, "album")} ({names})";
    }

    /// <summary>Paling banyak tiga nama field, sisanya dihitung: "Lyricist, Arranger, Producer +2".</summary>
    private static string FieldsText(IReadOnlyList<string> labels) =>
        labels.Count <= 3 ? string.Join(", ", labels) : $"{string.Join(", ", labels.Take(3))} +{labels.Count - 3}";

    /// <summary>
    /// Perkiraan sisa waktu dari rata-rata waktu per album sejauh ini (paling cepat sekitar satu per detik, batas
    /// MusicBrainzClient). Album yang sudah dicari sebelumnya tidak dihitung.
    /// </summary>
    private static string TimeLeft(int albums, TimeSpan perAlbum)
    {
        var each = perAlbum > TimeSpan.FromSeconds(1.1) ? perAlbum : TimeSpan.FromSeconds(1.1);
        double minutes = albums * each.TotalMinutes;
        return minutes < 1 ? "Less than a minute left." : $"About {Formatters.Count((int)Math.Ceiling(minutes), "minute")} left.";
    }

    /// <summary>
    /// Mengisi lagu yang tercentang, satu album sekali simpan: lagu yang sedang diputar hanya dilepas selama albumnya sendiri
    /// ditulis. Setiap lagu dibaca ulang tepat sebelum ditulis, jadi field yang sementara itu sudah terisi tidak ditimpa.
    /// Rilis yang semua lagunya beres langsung dicatat, supaya dilewati pemeriksaan berikutnya.
    /// </summary>
    private async Task FillCreditsAsync()
    {
        var selected = CreditsSection.SelectedRows.Select(r => (MbGapFill)r.Item).ToList();
        if (selected.Count == 0 || !await Dialogs.ConfirmAsync("Fill In Credits and Genres?",
                $"{Formatters.Count(selected.Count, "song")} will get the credits and genres shown, from MusicBrainz. Only empty "
                + "fields are filled in: the tags already in your files, the audio, and the artwork stay as they are. "
                + "Changed songs are copied again the next time you send them to a device.",
                "Fill In"))
            return;

        SetBusy(true);
        var failed = new List<(string Path, string Error)>();
        var problems = new List<string>();
        var selectedPaths = selected.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var checks = _creditChecks.ToDictionary(c => c.ReleaseId, StringComparer.OrdinalIgnoreCase);
        int filled = 0, done = 0, changed = 0;
        foreach (var album in selected.GroupBy(f => f.ReleaseId, StringComparer.OrdinalIgnoreCase))
        {
            CreditsSection.ShowStatus($"Filling in {Math.Min(done + 1, selected.Count)} of {selected.Count}…");
            var songs = album.ToList();
            done += songs.Count;
            // Satu album yang gagal (misalnya database tidak bisa ditulis) tidak menghentikan album lainnya
            try
            {
                var (edits, unreadable, changedSongs) = await Task.Run(() => ChangesStillEmpty(songs));
                failed.AddRange(unreadable);
                changed += changedSongs.Count;
                // Lagu yang berubah sejak diperiksa tidak diisi, jadi rilisnya belum selesai
                var albumFailed = unreadable.Select(f => f.Path).Concat(changedSongs).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (edits.Count > 0)
                {
                    var result = await App.TagEdits.SaveEachAsync(edits, null);
                    failed.AddRange(result.Failed);
                    albumFailed.UnionWith(result.Failed.Select(f => f.Path));
                    filled += edits.Count - result.Failed.Count;
                }

                if (checks.TryGetValue(album.Key, out var check) && MusicBrainzGaps.DoneAfterFill(check, selectedPaths, albumFailed))
                {
                    FetchedReleases.Remove(check.ReleaseId);
                    await Task.Run(() => App.Database.SaveMusicBrainzChecks([(check.ReleaseId, check.Songs)], DateTime.UtcNow));
                }
            }
            catch (Exception ex)
            {
                // Lagu yang sudah ditulis tetap terisi; album ini diperiksa lagi lain kali
                string name = _tracksByPath.TryGetValue(songs[0].Path, out var track) && !string.IsNullOrWhiteSpace(track.Album)
                    ? track.Album!
                    : Path.GetFileName(Path.GetDirectoryName(songs[0].Path)) ?? "";
                problems.Add($"Something went wrong with the album \"{name}\" ({ex.Message}).");
            }
        }
        if (changed > 0)
            problems.Add($"{Formatters.Count(changed, "song")} changed since the check, so {(changed == 1 ? "it was" : "they were")} left as {(changed == 1 ? "it is" : "they are")}. Check MusicBrainz again to include {(changed == 1 ? "it" : "them")}.");

        _creditChecks = [];
        CreditsSection.Show([], "", "");
        SetCreditsState(CreditsState.Idle);
        await FinishAsync(CreditsSection, filled > 0 ? $"Filled in {Formatters.Count(filled, "song")}." : "", failed, "Couldn't fill in",
            problems);
    }

    /// <summary>
    /// Perubahan yang masih boleh ditulis ke setiap lagu, dari tag yang dibaca sekarang (lihat MusicBrainzGaps.StillEmpty).
    /// <c>Changed</c>: lagu yang sejak diperiksa menjadi lagu lain atau tidak lagi aman ditulis, jadi tidak diisi.
    /// </summary>
    private static (List<(string Path, IReadOnlyDictionary<string, string> Changes)> Edits, List<(string Path, string Error)> Failed,
        List<string> Changed) ChangesStillEmpty(IReadOnlyList<MbGapFill> songs)
    {
        var edits = new List<(string Path, IReadOnlyDictionary<string, string> Changes)>();
        var failed = new List<(string Path, string Error)>();
        var changed = new List<string>();
        foreach (var fill in songs)
        {
            try
            {
                var changes = MusicBrainzGaps.StillEmpty(fill, MusicBrainzGaps.Read(fill.Path));
                if (changes is null)
                    changed.Add(fill.Path);
                else if (changes.Count > 0)
                    edits.Add((fill.Path, changes));
            }
            catch (Exception ex)
            {
                failed.Add((fill.Path, ex is FileNotFoundException ? "The file no longer exists." : ex.Message));
            }
        }
        return (edits, failed, changed);
    }
}
