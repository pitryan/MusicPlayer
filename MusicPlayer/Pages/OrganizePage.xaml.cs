using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;
using MusicPlayer.ViewModels;
using Windows.System;

namespace MusicPlayer.Pages;

/// <summary>
/// Organize Files: membaca tag seluruh library sekali saat halaman dibuka, lalu menyusun rencana (LibraryOrganizer.Plan)
/// setiap kali cakupan atau romaji berubah. Romaji yang belum diketahui dicari di MusicBrainz di belakang layar, satu artis
/// per permintaan; rencananya sudah bisa dipakai sebelum itu selesai.
/// </summary>
public sealed partial class OrganizePage : Page, IUnsavedChanges
{
    private const string AllFolders = "All library folders";
    private const string AllArtists = "All artists";

    private IReadOnlyList<string> _folders = [];
    private List<OrganizeTrack> _tracks = [];
    private Dictionary<string, ArtistRomaji> _romaji = new(StringComparer.OrdinalIgnoreCase);

    // Romaji dari nama folder artis di perangkat yang tersambung saat halaman dibuka ("ヨルシカ (Yorushika)")
    private IReadOnlyDictionary<string, string> _deviceRomaji = new Dictionary<string, string>();
    private OrganizePlan? _plan;
    private List<OrganizeMove> _moves = [];
    private List<OrganizeSkip> _skipped = [];

    private CancellationTokenSource? _loadCts, _lookupCts, _workCts;
    private bool _loading, _busy, _fillingCombos;
    private int _planVersion;

    public OrganizePage()
    {
        InitializeComponent();
    }

    // Tidak ada yang perlu disimpan, tapi selama file dipindah halaman ini tidak boleh ditinggalkan dan aplikasi tidak boleh
    // ditutup (lihat MainWindow): pemindahan yang terputus baru diselesaikan saat aplikasi dibuka lagi
    public bool HasUnsavedChanges => false;

    public bool IsSaving => _busy;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ = LoadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _loadCts?.Cancel();
        _lookupCts?.Cancel();
    }

    // ── Membaca library ─────────────────────────────────────

    private async Task LoadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _loading = true;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        LoadingText.Text = "Reading tags…";
        UpdateActions();

        var progress = new Progress<(int Done, int Total)>(p => LoadingText.Text = $"Reading tags… {p.Done} of {p.Total}");
        try
        {
            (_folders, _tracks) = await Task.Run(() => ReadLibrary(progress, cts.Token), cts.Token);
            var folders = _folders;
            _deviceRomaji = await Task.Run(() => ReadDeviceRomaji(folders), cts.Token);
            _romaji = App.Database.GetArtistRomaji().ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            LoadingText.Text = $"Couldn't read your library: {ex.Message}";
            return;
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loading = false;
                LoadingRing.IsActive = false;
                LoadingRing.Visibility = Visibility.Collapsed;
            }
        }

        LoadingText.Text = "";
        FillFolders();
        await ReplanAsync();
        _ = LookUpRomajiAsync();
    }

    /// <summary>Lagu library yang file-nya ada, dengan folder library-nya dan tag album artist lengkapnya (dari file).</summary>
    private static (IReadOnlyList<string> Folders, List<OrganizeTrack> Tracks) ReadLibrary(IProgress<(int, int)> progress,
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
            string? folder = normalized.Where(f => LibraryPaths.IsUnder(track.FilePath, f)).OrderByDescending(f => f.Length).FirstOrDefault();
            if (folder is null || !File.Exists(track.FilePath))
                continue;
            result.Add(LibraryOrganizer.WithArtistTags(OrganizeTrack.From(track, folder)));
            if (i % 20 == 0)
                progress.Report((i + 1, tracks.Count));
        }
        return (folders, result);
    }

    /// <summary>
    /// Nama folder artis di setiap drive lepas yang tersambung, di folder bernama sama dengan folder library-nya
    /// (H:\Japan\…, H:\Vocaloid\…), seperti struktur yang dipakai Device sync. Drive yang tidak terbaca dilewati.
    /// </summary>
    private static IReadOnlyDictionary<string, string> ReadDeviceRomaji(IReadOnlyList<string> libraryFolders)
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

    private void FillFolders()
    {
        _fillingCombos = true;
        string? selected = FolderCombo.SelectedItem as string;
        FolderCombo.Items.Clear();
        FolderCombo.Items.Add(AllFolders);
        foreach (string folder in _folders)
            FolderCombo.Items.Add(LibraryPaths.DisplayName(folder));
        FolderCombo.SelectedItem = selected is not null && FolderCombo.Items.Contains(selected) ? selected : AllFolders;
        _fillingCombos = false;
    }

    private string? SelectedFolder()
    {
        if (FolderCombo.SelectedItem is not string name || name == AllFolders)
            return null;
        return _folders.Select(LibraryPaths.NormalizeFolder).FirstOrDefault(f => LibraryPaths.DisplayName(f) == name);
    }

    private string? SelectedArtist() =>
        ArtistCombo.SelectedItem is ComboBoxItem { Tag: string name } ? name : null;

    private void Scope_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingCombos || _loading)
            return;
        _ = ReplanAsync();
    }

    // ── Rencana ─────────────────────────────────────────────

    private RomajiNames CurrentRomaji()
    {
        var overrides = _romaji.Values.Where(r => r.User is not null)
            .ToDictionary(r => r.Name, r => r.User!, StringComparer.OrdinalIgnoreCase);
        var known = new Dictionary<string, ArtistRomaji>(_romaji, StringComparer.OrdinalIgnoreCase);
        return new RomajiNames(overrides, (name, _) => known.TryGetValue(name, out var row) ? row.MusicBrainz : null)
        {
            FromDevice = _deviceRomaji,
        };
    }

    private async Task ReplanAsync()
    {
        if (_busy)
            return;
        int version = ++_planVersion;
        string? folder = SelectedFolder();
        var tracks = _tracks;
        var romaji = CurrentRomaji();
        Func<OrganizeTrack, bool>? scope = folder is null
            ? null
            : t => string.Equals(LibraryPaths.NormalizeFolder(t.LibraryFolder), folder, StringComparison.OrdinalIgnoreCase);

        OrganizePlan plan;
        try
        {
            plan = await Task.Run(() => LibraryOrganizer.Plan(tracks, romaji, scope));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SummaryText.Text = $"Couldn't check your music folders: {ex.Message}";
            return;
        }
        if (version != _planVersion)
            return; // rencana yang lebih baru sudah diminta
        _plan = plan;

        FillArtists(plan);
        string? artist = SelectedArtist();
        bool Chosen(string name) => artist is null || string.Equals(name, artist, StringComparison.OrdinalIgnoreCase);
        _moves = plan.Moves.Where(m => Chosen(m.Artist)).ToList();
        _skipped = plan.Skipped.Where(s => Chosen(s.Artist)).ToList();

        RomajiList.ItemsSource = plan.Artists
            .Where(a => a.NeedsRomaji && Chosen(a.Name))
            .Select(a => new RomajiRow { Artist = a, Romaji = a.Romaji ?? "", Source = Describe(a) })
            .ToList();
        ChangesTab.Text = $"Changes ({_moves.Count})";
        SkippedTab.Text = $"Skipped ({_skipped.Count})";
        ShowRows();

        SummaryText.Text = _moves.Count == 0 && _skipped.Count == 0
            ? "Everything here is already organized."
            : $"{Formatters.Count(_moves.Count, "song")} will be moved or renamed."
              + (artist is null && plan.Unchanged > 0 ? $" {Formatters.Count(plan.Unchanged, "song")} already in place." : "")
              + (_skipped.Count > 0 ? $" {Formatters.Count(_skipped.Count, "song")} skipped." : "");
        UpdateActions();
    }

    private void FillArtists(OrganizePlan plan)
    {
        _fillingCombos = true;
        string? selected = SelectedArtist();
        ArtistCombo.Items.Clear();
        ArtistCombo.Items.Add(new ComboBoxItem { Content = AllArtists });
        ComboBoxItem? keep = null;
        foreach (var artist in plan.Artists)
        {
            var item = new ComboBoxItem { Content = artist.Folder, Tag = artist.Name };
            ArtistCombo.Items.Add(item);
            if (selected is not null && string.Equals(artist.Name, selected, StringComparison.OrdinalIgnoreCase))
                keep = item;
        }
        ArtistCombo.SelectedItem = keep ?? ArtistCombo.Items[0];
        _fillingCombos = false;
    }

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => ShowRows();

    private void ShowRows()
    {
        bool changes = Tabs.SelectedItem != SkippedTab;
        var rows = changes
            ? _moves.Select(m => new OrganizeRow { Old = Relative(m.Source), New = Relative(m.Target) }).ToList()
            : _skipped.Select(s => new OrganizeRow
            {
                Old = Relative(s.Source),
                New = s.Target is { } target ? Relative(target) : "",
                Problem = Describe(s.Problem),
            }).ToList();
        PreviewList.ItemsSource = rows;
        EmptyText.Text = changes ? "Nothing to change here." : "No songs were skipped.";
        EmptyText.Visibility = rows.Count == 0 && _plan is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Path dari nama folder library-nya: "Japan\ヨルシカ\盗作\14 花に亡霊.flac".</summary>
    private string Relative(string path)
    {
        string? folder = _folders.Select(LibraryPaths.NormalizeFolder)
            .Where(f => LibraryPaths.IsUnder(path, f)).OrderByDescending(f => f.Length).FirstOrDefault();
        return folder is null ? path : Path.Combine(LibraryPaths.DisplayName(folder), path[folder.Length..]);
    }

    private static string Describe(OrganizeProblem problem) => problem switch
    {
        OrganizeProblem.MissingTags => "The artist, album, or title tag is empty.",
        OrganizeProblem.SameTarget => "Another song would get the same name. Check their titles and track numbers.",
        OrganizeProblem.TargetExists => "Another file already has this name. Nothing is overwritten.",
        OrganizeProblem.LyricsExist => "A lyric file with this name already belongs to another file.",
        OrganizeProblem.PathTooLong => "The new path would be too long for Windows.",
        _ => "",
    };

    private string Describe(OrganizeArtist artist) => artist.Source switch
    {
        RomajiSource.User => artist.Romaji is null ? "Your choice: original name only" : "Your choice",
        RomajiSource.Folder => "From the current folder name",
        RomajiSource.MusicBrainz => "From MusicBrainz",
        RomajiSource.Device => "From the folder name on your device",
        _ when _romaji.TryGetValue(artist.Name, out var row) && row.FetchedUtc is not null => "Not found on MusicBrainz",
        _ when _lookupCts is { IsCancellationRequested: false } => "Looking up on MusicBrainz…",
        _ => "No romaji yet",
    };

    // ── Romaji ──────────────────────────────────────────────

    /// <summary>
    /// Mencari romaji artis yang belum pernah dicari, satu per satu (MusicBrainzClient menjaga batas 1 permintaan per detik).
    /// Setiap hasil disimpan dan rencananya disusun ulang. Kalau MusicBrainz tidak bisa dihubungi, pencarian berhenti dan
    /// dicoba lagi saat halaman ini dibuka lain kali.
    /// </summary>
    private async Task LookUpRomajiAsync()
    {
        _lookupCts?.Cancel();
        var cts = _lookupCts = new CancellationTokenSource();
        var tracks = _tracks;
        var known = CurrentRomaji(); // di UI thread: _romaji juga diubah di sini
        var plan = await Task.Run(() => LibraryOrganizer.Plan(tracks, known), cts.Token);
        var missing = plan.Artists
            .Where(a => a.NeedsRomaji && a.Source == RomajiSource.None
                        && !(_romaji.TryGetValue(a.Name, out var row) && row.FetchedUtc is not null))
            .ToList();
        // MusicBrainz sering menolak atau lambat menjawab sesekali: artis yang gagal dilewati (tidak dicatat, jadi dicari lagi
        // lain kali), dan pencarian baru berhenti kalau beberapa permintaan berturut-turut gagal
        const int GiveUpAfter = 3;
        int failed = 0, failedInARow = 0;
        try
        {
            for (int i = 0; i < missing.Count && !cts.IsCancellationRequested && failedInARow < GiveUpAfter; i++)
            {
                var artist = missing[i];
                RomajiText.Text = $"Looking up romaji on MusicBrainz… {i + 1} of {missing.Count}";
                (string? Romaji, string? Mbid) found;
                try
                {
                    found = await ArtistRomajiFinder.FindAsync(App.MusicBrainz, artist.Name, artist.MusicBrainzId, cts.Token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cts.IsCancellationRequested)
                {
                    failed++;
                    failedInARow++;
                    continue;
                }
                failedInARow = 0;
                App.Database.SaveMusicBrainzRomaji(artist.Name, found.Mbid, found.Romaji, DateTime.UtcNow);
                _romaji[artist.Name] = App.Database.GetArtistRomaji().First(r => string.Equals(r.Name, artist.Name, StringComparison.OrdinalIgnoreCase));
                if (found.Romaji is not null)
                    await ReplanAsync();
            }
            RomajiText.Text = failedInARow >= GiveUpAfter
                ? "MusicBrainz isn't answering right now, so some artists keep only their original name for now. They're looked up again next time you open this page."
                : failed > 0
                    ? $"MusicBrainz didn't answer for {Formatters.Count(failed, "artist")}. They're looked up again next time you open this page."
                    : "Romaji comes from MusicBrainz. Change it if you'd like another spelling, or clear it to use only the original name.";
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            // Database tidak bisa ditulis: dicoba lagi lain kali
            RomajiText.Text = $"Couldn't save the romaji: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_lookupCts, cts))
                _lookupCts = null;
        }
        await ReplanAsync(); // keterangan "Looking up…" diganti
    }

    private void Romaji_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && sender is TextBox box)
        {
            e.Handled = true;
            SaveRomaji(box);
        }
    }

    private void Romaji_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
            SaveRomaji(box);
    }

    private void SaveRomaji(TextBox box)
    {
        if (_busy || box.Tag is not RomajiRow row)
            return;
        string text = box.Text.Trim();
        if (text == (row.Artist.Romaji ?? ""))
            return;
        row.Romaji = text;
        App.Database.SaveUserRomaji(row.Name, text);
        Remember(row.Name, text);
        _ = ReplanAsync();
    }

    private void ResetRomaji_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || (sender as FrameworkElement)?.Tag is not RomajiRow row)
            return;
        App.Database.SaveUserRomaji(row.Name, null);
        Remember(row.Name, null);
        _ = ReplanAsync();
    }

    private void Remember(string name, string? user) =>
        _romaji[name] = _romaji.TryGetValue(name, out var row)
            ? row with { User = user }
            : new ArtistRomaji(name, null, null, null, user);

    // ── Menerapkan ──────────────────────────────────────────

    private void UpdateActions()
    {
        ApplyButton.Content = _moves.Count > 0 ? $"Organize {Formatters.Count(_moves.Count, "Song")}" : "Organize";
        ApplyButton.IsEnabled = !_busy && !_loading && _moves.Count > 0;
        FolderCombo.IsEnabled = ArtistCombo.IsEnabled = !_busy && !_loading;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _moves.Count == 0)
            return;
        var moves = _moves.ToList();

        // Scan yang sedang berjalan sudah membaca daftar file lama; Organize Files lain (halaman lain) sedang berjalan
        if (LibraryScanState.IsRunning || LibraryScanState.IsPaused)
        {
            ShowResult("Wait for the library scan to finish, then try again.");
            return;
        }
        if (!await FinishEarlierRunAsync())
            return;
        if (!await Dialogs.ConfirmAsync(
                $"Organize {Formatters.Count(moves.Count, "Song")}?",
                "Their folders and file names change as shown. Lyric files move with them, and their play history, favourites, and playlists follow. Tags aren't changed, and no file is ever overwritten.",
                "Organize"))
            return;
        if (LibraryScanState.IsRunning || LibraryScanState.IsPaused)
        {
            ShowResult("Wait for the library scan to finish, then try again.");
            return;
        }

        _lookupCts?.Cancel();
        var cts = _workCts = new CancellationTokenSource();
        _busy = true;
        ApplyButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        ProgressPanel.Visibility = Visibility.Visible;
        ResultText.Visibility = Visibility.Collapsed;
        ProgressText.Text = "Starting…";
        ProgressBar.Value = 0;
        UpdateActions();

        var progress = new Progress<OrganizeProgress>(p =>
        {
            ProgressText.Text = $"Moving {p.Done} of {p.Total} · {p.FileName}";
            ProgressBar.Value = p.Total > 0 ? (double)p.Done / p.Total : 0;
        });

        OrganizeResult? result = null;
        string? error = null;
        using (LibraryScanState.Pause())
        {
            try
            {
                // Lagu yang sedang diputar dilepas dulu (file yang terbuka tidak bisa dipindah), lalu dimuat lagi dari path barunya
                await App.Playback.WithFilesReleasedAsync(moves.Select(m => m.Source).ToList(), async () =>
                {
                    var folders = _folders;
                    try
                    {
                        result = await Task.Run(() => LibraryOrganizer.Apply(moves, folders, App.Database, App.OrganizeJournalPath, progress, cts.Token));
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
            finally
            {
                _busy = false;
                ProgressPanel.Visibility = Visibility.Collapsed;
                CancelButton.Visibility = Visibility.Collapsed;
                ApplyButton.Visibility = Visibility.Visible;
            }

            if (result is { Moved.Count: > 0 })
            {
                App.Favourites.Reload();
                App.Playlists.NotifyChanged();
                App.TagEdits.MarkLibraryChanged();
                App.MainWindow.RefreshFolderItems();
                if (App.Playback.CurrentTrack is { } current && result.Moved.Any(m => string.Equals(m.New, current.FilePath, StringComparison.OrdinalIgnoreCase)))
                    App.Lyrics.Retry();

                var moved = result.Moved.ToDictionary(m => m.Old, m => m.New, StringComparer.OrdinalIgnoreCase);
                _tracks = _tracks.Select(t => moved.TryGetValue(t.FilePath, out string? path) ? t with { FilePath = path } : t).ToList();
            }
        }

        ShowResult(error is not null
            ? $"Stopped: {error} Songs that were already moved keep their new names, with their history, favourites, and playlists."
            : Describe(result!));

        // Setelah error, yang sudah pindah dicatat oleh LibraryOrganizer.Recover: lagu diantrean dan daftar ini dibaca ulang
        if (error is not null)
        {
            App.Favourites.Reload();
            App.Playlists.NotifyChanged();
            App.TagEdits.MarkLibraryChanged();
            await LoadAsync();
        }
        else
        {
            await ReplanAsync();
        }
    }

    private static string Describe(OrganizeResult result)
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

    /// <summary>
    /// Organize Files sebelumnya yang terputus dan belum bisa diselesaikan karena drive-nya tidak tersambung: pengguna
    /// memilih menyambungkannya dulu atau melupakannya. False kalau Organize Files kali ini tidak boleh berjalan.
    /// </summary>
    private async Task<bool> FinishEarlierRunAsync()
    {
        string? song;
        try
        {
            LibraryOrganizer.Recover(App.OrganizeJournalPath, App.Database);
            song = LibraryOrganizer.UnfinishedSong(App.OrganizeJournalPath);
        }
        catch (Exception ex)
        {
            ShowResult($"Couldn't finish the last Organize Files run: {ex.Message}");
            return false;
        }
        if (song is null)
            return true;

        if (!await Dialogs.ConfirmAsync(
                "Last Organize Didn't Finish",
                $"The last Organize Files run stopped while moving \"{song}\", and its drive isn't connected. Connect the drive and try again, or forget about it. If that song was already moved, the next scan adds it as a new song, without its play history.",
                "Forget It"))
            return false;
        try
        {
            LibraryOrganizer.DiscardUnfinished(App.OrganizeJournalPath, App.Database);
            return true;
        }
        catch (Exception ex)
        {
            ShowResult($"Couldn't forget the last Organize Files run: {ex.Message}");
            return false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        _workCts?.Cancel();
    }

    private void ShowResult(string message)
    {
        ResultText.Text = message;
        ResultText.Visibility = Visibility.Visible;
    }
}
