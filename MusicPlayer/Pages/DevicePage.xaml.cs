using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;
using MusicPlayer.ViewModels;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace MusicPlayer.Pages;

/// <summary>
/// Device: sync seluruh library dengan pemutar portabel atau kartu SD (lihat <see cref="DeviceSync"/>). Drive lepas dikenali
/// sendiri (RemovableDrives); yang pernah di-sync dipilih lebih dulu. Selama penyalinan halaman ini tidak bisa ditinggalkan
/// (IsSaving), tapi lagu tetap bisa diputar.
/// </summary>
public sealed partial class DevicePage : Page, IUnsavedChanges
{
    private enum Tab { PcOnly, DeviceOnly, Update, Playlists }

    private const string DeviceSetting = "DeviceLastDrive";
    private const string HideExtrasSetting = "DeviceHideExtras";

    // Versi lain dari lagu yang sama, yang jarang diputar di pemutar portabel
    private static readonly Regex Extras = new(@"instrumental|\binst\b|\(inst\.?\)|off ?vocal|tv ?size|tv ?ver|karaoke",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private RemovableDrive? _drive;
    private DeviceSyncState? _state;
    private IReadOnlyList<string> _folders = [];
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _workCts;
    private Tab _tab = Tab.PcOnly;
    private bool _busy;
    private bool _filling;

    public DevicePage()
    {
        InitializeComponent();
        Animations.AttachVisibilityFade(ProgressPanel);
    }

    public bool HasUnsavedChanges => false;

    public bool IsSaving => _busy;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _filling = true;
        ResizeBox.IsChecked = AppSettings.Get(DeviceSender.ResizeCoversKey, true);
        HideExtrasBox.IsChecked = AppSettings.Get(HideExtrasSetting, false);
        _filling = false;
        RemovableDrives.Changed += OnDrivesChanged;
        FillDrives();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        RemovableDrives.Changed -= OnDrivesChanged;
        _loadCts?.Cancel();
    }

    private void OnDrivesChanged(object? sender, EventArgs e)
    {
        if (!_busy)
            FillDrives();
    }

    private void FillDrives()
    {
        var drives = RemovableDrives.GetDrives();
        string last = AppSettings.Get(DeviceSetting, "");
        var pick = drives.FirstOrDefault(d => Key(d) == last)
                   ?? drives.FirstOrDefault(d => d.HasSyncNote)
                   ?? drives.FirstOrDefault();

        _filling = true;
        DriveCombo.ItemsSource = drives;
        DriveCombo.SelectedItem = pick;
        _filling = false;

        if (pick is null)
        {
            _drive = null;
            _state = null;
            ShowNoDevice();
        }
        else if (_drive is null || Key(_drive) != Key(pick) || _state is null)
        {
            _ = LoadAsync(pick);
        }
    }

    private static string Key(RemovableDrive drive) => $"{drive.Label}|{drive.Root}";

    private void DriveCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || DriveCombo.SelectedItem is not RemovableDrive drive)
            return;
        AppSettings.Set(DeviceSetting, Key(drive));
        _ = LoadAsync(drive);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        ResultText.Visibility = Visibility.Collapsed;
        FillDrives();
        if (_drive is not null)
            _ = LoadAsync(_drive);
    }

    private void ShowNoDevice()
    {
        StorageText.Text = "";
        StorageBar.Visibility = Visibility.Collapsed;
        SummaryText.Text = "";
        RowList.ItemsSource = null;
        EmptyText.Text = "Connect your portable player (in USB drive mode) or put its SD card in a card reader. It appears here by itself.";
        EmptyText.Visibility = Visibility.Visible;
        UpdateActions();
    }

    /// <summary>Membaca isi perangkat dan membandingkannya dengan library. Pertama kali beberapa detik, berikutnya cepat.</summary>
    private async Task LoadAsync(RemovableDrive drive)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _drive = drive;
        _state = null;
        RowList.ItemsSource = null;
        EmptyText.Visibility = Visibility.Collapsed;
        ReadingRing.IsActive = true;
        ReadingRing.Visibility = Visibility.Visible;
        SummaryText.Text = $"Reading {drive.ShortName}…";
        ResizeText.Text = $"Resize covers for {drive.ShortName}: a {DeviceCover.MaxSide} px JPEG that portable players can show. Your library stays as it is.";
        ShowStorage();
        UpdateActions();

        try
        {
            var (state, folders) = await Task.Run(() =>
            {
                var folders = App.Database.GetFolders();
                if (DeviceCopy.IsInsideLibrary(drive.Root, folders))
                    return ((DeviceSyncState?)null, folders);
                var tracks = App.Database.GetTracks();
                var manifest = DeviceManifest.Load(drive.Root);
                DeviceCopy.RefreshIndex(drive.Root, manifest, null, cts.Token);
                // Riwayat pindah dari Organize Files: salinan lagu yang dipindah di PC cukup dipindah di perangkat
                return (DeviceSync.Analyze(tracks, folders, drive.Root, manifest, App.Database.GetPathMoves()), folders);
            }, cts.Token);
            if (cts.IsCancellationRequested)
                return;
            _folders = folders;
            if (state is null)
            {
                SummaryText.Text = $"{drive.DisplayName} is part of your library, so it can't be synced. Sync a portable player or SD card that isn't a library folder.";
                return;
            }
            _state = state;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
                SummaryText.Text = $"Couldn't read {drive.ShortName}: {ex.Message}";
            return;
        }
        finally
        {
            if (!cts.IsCancellationRequested)
            {
                ReadingRing.IsActive = false;
                ReadingRing.Visibility = Visibility.Collapsed;
            }
        }

        ShowState();
    }

    private void ShowStorage()
    {
        if (_drive is null)
            return;
        try
        {
            var info = new DriveInfo(_drive.Root);
            long used = info.TotalSize - info.AvailableFreeSpace;
            StorageText.Text = $"{Formatters.FileSize(used)} used of {Formatters.FileSize(info.TotalSize)} · {Formatters.FileSize(info.AvailableFreeSpace)} free";
            StorageBar.Value = info.TotalSize > 0 ? (double)used / info.TotalSize : 0;
            StorageBar.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StorageText.Text = "";
            StorageBar.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowState()
    {
        if (_state is not { } state || _drive is null)
            return;

        int synced = state.Songs.Count(s => s.Status == DeviceSongStatus.Synced);
        int update = state.Songs.Count(s => s.Status == DeviceSongStatus.NeedsUpdate);
        int pcOnly = state.Songs.Count(s => s.Status is DeviceSongStatus.PcOnly or DeviceSongStatus.Conflict);
        var parts = new List<string>
        {
            $"{synced} synced",
            update + state.NewLyrics.Count > 0 ? $"{update} to update" + (state.NewLyrics.Count > 0 ? $" (and {Formatters.Count(state.NewLyrics.Count, "new lyrics file")})" : "") : "nothing to update",
            $"{pcOnly} only on this PC",
            $"{state.DeviceOnly.Count} only on {_drive.ShortName}",
        };
        SummaryText.Text = string.Join(" · ", parts);
        FillTab();
    }

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        _tab = sender.SelectedItem == DeviceOnlyTab ? Tab.DeviceOnly
            : sender.SelectedItem == UpdateTab ? Tab.Update
            : sender.SelectedItem == PlaylistsTab ? Tab.Playlists
            : Tab.PcOnly;
        ResultText.Visibility = Visibility.Collapsed;
        FillTab();
    }

    private void HideExtras_Changed(object sender, RoutedEventArgs e)
    {
        if (_filling)
            return;
        AppSettings.Set(HideExtrasSetting, HideExtrasBox.IsChecked == true);
        FillTab();
    }

    private void Resize_Changed(object sender, RoutedEventArgs e)
    {
        if (!_filling)
            AppSettings.Set(DeviceSender.ResizeCoversKey, ResizeBox.IsChecked == true);
    }

    private void FillTab()
    {
        HideExtrasBox.Visibility = _tab == Tab.PcOnly ? Visibility.Visible : Visibility.Collapsed;
        ResizeBox.Visibility = _tab == Tab.DeviceOnly ? Visibility.Collapsed : Visibility.Visible;
        if (_state is not { } state || _drive is not { } drive)
        {
            TabDescription.Text = "";
            UpdateActions();
            return;
        }

        List<DeviceRow> rows;
        string empty;
        switch (_tab)
        {
            case Tab.DeviceOnly:
                rows = state.DeviceOnly
                    .GroupBy(f => Path.GetDirectoryName(f.RelativePath) ?? "", StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                    .Select(g => new DeviceRow
                    {
                        Title = g.Key.Length > 0 ? Path.GetFileName(g.Key) : drive.ShortName,
                        Subtitle = Path.GetDirectoryName(g.Key) ?? "",
                        Detail = $"{Formatters.Count(g.Count(), "song")} · {Formatters.FileSize(g.Sum(f => f.File.Size))}",
                        Files = g.ToList(),
                    })
                    .ToList();
                TabDescription.Text = $"Songs on {drive.ShortName} that aren't in your library. Copy to Library puts them in the library folder with the same name, keeping their folders. {drive.ShortName} stays as it is.";
                empty = $"Every song on {drive.ShortName} is in your library.";
                break;

            case Tab.Update:
                rows = AlbumRows(state.Songs.Where(s => s.Status == DeviceSongStatus.NeedsUpdate));
                TabDescription.Text = $"Songs on {drive.ShortName} that differ from this PC: edited tags, another version, or another folder. Update replaces them with the version on this PC, in the same folders as on this PC. Songs that were only renamed on this PC are moved on {drive.ShortName} without copying them again."
                    + (state.NewLyrics.Count > 0 ? $" {Formatters.Count(state.NewLyrics.Count, "new lyrics file")} for songs already there are sent too." : "");
                empty = state.NewLyrics.Count > 0
                    ? $"Only lyrics to send: {Formatters.Count(state.NewLyrics.Count, "new lyrics file")}."
                    : $"Every song on {drive.ShortName} matches this PC.";
                break;

            case Tab.Playlists:
                rows = App.Playlists.GetAll()
                    .Select(p => new DeviceRow
                    {
                        Title = p.Name,
                        Subtitle = (p.IsSmart ? "Smart playlist · " : "") + Formatters.Count(p.TrackCount, "song"),
                        Detail = File.Exists(PlaylistPath(drive, p.Name)) ? $"On {drive.ShortName}" : "",
                        Playlist = p,
                    })
                    .ToList();
                TabDescription.Text = $"Sending a playlist copies its songs that aren't on {drive.ShortName} yet, then saves the playlist there as an .m3u file. Send it again after changing it.";
                empty = "You don't have any playlists yet.";
                break;

            default:
                bool hide = HideExtrasBox.IsChecked == true;
                var pcOnly = state.Songs.Where(s => s.Status == DeviceSongStatus.PcOnly
                                                   && !(hide && Extras.IsMatch(s.Track.Title ?? Path.GetFileName(s.Track.FilePath))));
                rows = AlbumRows(pcOnly);
                int conflicts = state.Songs.Count(s => s.Status == DeviceSongStatus.Conflict);
                TabDescription.Text = $"Songs in your library that aren't on {drive.ShortName} yet. They're copied into the same folders as on this PC."
                    + (conflicts > 0 ? $" {Formatters.Count(conflicts, "song")} can't be copied because another file is already in its place." : "");
                empty = $"Every song in your library is on {drive.ShortName}.";
                break;
        }

        _filling = true;
        RowList.ItemsSource = rows;
        _filling = false;
        EmptyText.Text = empty;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionButton.Content = _tab switch
        {
            Tab.DeviceOnly => "Copy to Library",
            Tab.Update => "Update",
            Tab.Playlists => "Send Playlists",
            _ => $"Copy to {drive.ShortName}",
        };
        UpdateActions();
    }

    private static List<DeviceRow> AlbumRows(IEnumerable<DeviceSongState> songs) => songs
        .GroupBy(s => (Artist: s.Track.AlbumArtist ?? s.Track.Artist ?? "Unknown Artist", Album: s.Track.Album ?? "Unknown Album"))
        .OrderBy(g => g.Key.Artist, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(g => g.Key.Album, StringComparer.CurrentCultureIgnoreCase)
        .Select(g => new DeviceRow
        {
            Title = g.Key.Album,
            Subtitle = g.Key.Artist,
            // Lagu yang hanya dipindah di PC tidak disalin ulang, jadi ukurannya tidak dihitung
            Detail = g.All(s => s.Moved)
                ? $"{Formatters.Count(g.Count(), "song")} · renamed on this PC"
                : $"{Formatters.Count(g.Count(), "song")} · {Formatters.FileSize(g.Where(s => !s.Moved).Sum(s => s.Track.FileSize))}",
            Songs = g.OrderBy(s => s.Track.DiscNumber).ThenBy(s => s.Track.TrackNumber).ToList(),
        })
        .ToList();

    private IReadOnlyList<DeviceRow> SelectedRows => RowList.SelectedItems.OfType<DeviceRow>().ToList();

    private void RowList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling)
            UpdateActions();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (RowList.Items.Count > 0 && RowList.SelectedItems.Count == RowList.Items.Count)
            RowList.DeselectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(0, (uint)RowList.Items.Count));
        else if (RowList.Items.Count > 0)
            RowList.SelectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(0, (uint)RowList.Items.Count));
    }

    private void UpdateActions()
    {
        var selected = SelectedRows;
        bool lyricsOnly = _tab == Tab.Update && _state is { NewLyrics.Count: > 0 };
        ActionButton.IsEnabled = !_busy && _state is not null && (selected.Count > 0 || lyricsOnly);
        SelectAllButton.IsEnabled = !_busy && RowList.Items.Count > 0;
        SelectAllButton.Content = RowList.Items.Count > 0 && selected.Count == RowList.Items.Count ? "Select None" : "Select All";
        DriveCombo.IsEnabled = RefreshButton.IsEnabled = Tabs.IsEnabled = !_busy;

        SelectionText.Text = _tab switch
        {
            _ when selected.Count == 0 => "",
            Tab.Playlists => $"{Formatters.Count(selected.Count, "playlist")} selected",
            Tab.DeviceOnly => $"{Formatters.Count(selected.Sum(r => r.Files.Count), "song")} · {Formatters.FileSize(selected.Sum(r => r.Files.Sum(f => f.File.Size)))} selected",
            _ => $"{Formatters.Count(selected.Sum(r => r.Songs.Count), "song")} · {Formatters.FileSize(selected.Sum(r => r.Songs.Sum(s => s.Track.FileSize)))} selected",
        };
    }

    private async void Action_Click(object sender, RoutedEventArgs e)
    {
        // async void: error apa pun ditampilkan di halaman, tidak boleh membuat aplikasi berhenti
        try
        {
            await ActAsync();
        }
        catch (Exception ex)
        {
            ShowResult($"Something went wrong: {ex.Message}");
        }
    }

    private async Task ActAsync()
    {
        if (_state is not { } state || _drive is not { } drive)
            return;
        var selected = SelectedRows;
        ResultText.Visibility = Visibility.Collapsed;

        switch (_tab)
        {
            case Tab.PcOnly:
            case Tab.Update:
            {
                var songs = selected.SelectMany(r => r.Songs).ToList();
                // Lagu baru; lagu yang pindah folder butuh tempat untuk satu batch (versi barunya tersalin sebelum versi lamanya
                // dihapus); lagu yang diganti di tempatnya cukup tempat untuk satu salinan sementara
                // Lagu yang hanya dipindah (Moved) tidak butuh tempat
                var updates = songs.Where(s => s.Status == DeviceSongStatus.NeedsUpdate && !s.Moved).ToList();
                bool InPlace(DeviceSongState s) => string.Equals(s.DevicePath, s.Target, StringComparison.OrdinalIgnoreCase);
                long needed = songs.Where(s => s.Status == DeviceSongStatus.PcOnly).Sum(s => s.Track.FileSize)
                              + updates.Where(s => !InPlace(s)).OrderByDescending(s => s.Track.FileSize).Take(DeviceSync.BatchSize).Sum(s => s.Track.FileSize)
                              + updates.Where(InPlace).Select(s => s.Track.FileSize).DefaultIfEmpty(0).Max();
                if (FreeSpace(drive) is { } free && needed > free)
                {
                    ShowResult($"These songs need {Formatters.FileSize(needed)}, but {drive.ShortName} only has {Formatters.FileSize(free)} free.");
                    return;
                }
                bool update = _tab == Tab.Update;
                var shrink = ResizeBox.IsChecked == true ? DeviceSender.ShrinkCoverAsync : (Func<byte[], Task<byte[]?>>?)null;
                await RunAsync(async (token, progress) =>
                {
                    var result = await DeviceSync.SendAsync(state, songs, shrink, progress, token, includeNewLyrics: update);
                    return Describe(result, drive, update);
                });
                break;
            }
            case Tab.DeviceOnly:
                await CopyToLibraryAsync(state, drive, selected.SelectMany(r => r.Files).ToList());
                break;
            case Tab.Playlists:
                await SendPlaylistsAsync(state, drive, selected.Select(r => r.Playlist!).ToList());
                break;
        }
    }

    private static string Describe(DeviceSendResult result, RemovableDrive drive, bool update)
    {
        var text = new StringBuilder(result.Copied switch
        {
            0 when result.Moved > 0 => "",
            0 when update => "Lyrics sent.",
            0 => "Nothing was copied.",
            _ => $"{Formatters.Count(result.Copied, "song")} {(update ? "updated on" : "copied to")} {drive.ShortName}.",
        });
        if (result.Moved > 0)
            text.Append($"{(text.Length > 0 ? " " : "")}{Formatters.Count(result.Moved, "song")} moved to {(result.Moved == 1 ? "its" : "their")} new folder on {drive.ShortName}.");
        if (result.Removed > 0)
            text.Append($" {Formatters.Count(result.Removed, "old version")} in other folders {(result.Removed == 1 ? "was" : "were")} removed.");
        if (result.Skipped.Count > 0)
            text.Append($" {Formatters.Count(result.Skipped.Count, "song")} skipped: another file is already in its place.");
        if (result.Rejected.Count > 0)
            text.Append($" {Formatters.Count(result.Rejected.Count, "song")} couldn't be verified after copying, so {(result.Rejected.Count == 1 ? "it was" : "they were")} left as before. {(result.Rejected.Count == 1 ? "It's" : "They're")} tried again next time.");
        return text.ToString();
    }

    /// <summary>Lagu dari perangkat ke library. Folder teratas yang bukan nama folder library (misalnya NIKI) ditanyakan dulu.</summary>
    private async Task CopyToLibraryAsync(DeviceSyncState state, RemovableDrive drive, IReadOnlyList<DeviceOnlyFile> files)
    {
        var plan = DeviceSync.PlanImport(files, drive.Root, _folders, null);
        string? other = null;
        if (plan.Unmapped.Count > 0)
        {
            var tops = plan.Unmapped.Select(f => f.RelativePath.Split(Path.DirectorySeparatorChar)[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var dialog = new ContentDialog
            {
                Title = "Choose a Library Folder",
                Content = new TextBlock
                {
                    Text = $"{string.Join(", ", tops.Take(5))}{(tops.Count > 5 ? ", …" : "")} {(tops.Count == 1 ? "isn't" : "aren't")} the name of a library folder. Choose the folder to copy {(tops.Count == 1 ? "it" : "them")} into; the folders inside are kept (for example {tops[0]}\\…). The folder is added to your library if it isn't part of it yet.",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "Choose Folder…",
                SecondaryButtonText = plan.Items.Count > 0 ? "Skip These Songs" : "",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,
            };
            var answer = await dialog.ShowAsync();
            if (answer == ContentDialogResult.None)
                return;
            if (answer == ContentDialogResult.Primary)
            {
                var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
                picker.FileTypeFilter.Add("*");
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
                if (await picker.PickSingleFolderAsync() is not { } folder)
                    return;
                other = folder.Path;
                if (string.IsNullOrWhiteSpace(other))
                {
                    ShowResult("That folder can't be used. Choose a folder on this PC.");
                    return;
                }
                if (DeviceCopy.IsInsideLibrary(drive.Root, [other]) || LibraryPaths.IsUnder(other, LibraryPaths.NormalizeFolder(drive.Root)))
                {
                    ShowResult($"Choose a folder on this PC, not on {drive.ShortName}.");
                    return;
                }

                // Folder yang berisi folder library lain akan menggabungkannya menjadi satu folder library, sehingga struktur
                // folder di perangkat ikut berubah
                string chosen = LibraryPaths.NormalizeFolder(other);
                if (_folders.Any(f => !string.Equals(LibraryPaths.NormalizeFolder(f), chosen, StringComparison.OrdinalIgnoreCase)
                                      && LibraryPaths.IsUnder(LibraryPaths.NormalizeFolder(f), chosen)))
                {
                    ShowResult("That folder contains other library folders. Choose a folder inside your library, or a new folder of its own next to your other music folders.");
                    return;
                }
                plan = DeviceSync.PlanImport(files, drive.Root, _folders, other);
            }
        }

        bool addedFolder = false;
        await RunAsync(async (token, progress) =>
        {
            int imported = await DeviceSync.ImportAsync(state, plan, progress, token);
            var text = new StringBuilder($"{Formatters.Count(imported, "song")} copied to your library.");
            if (plan.Conflicts.Count > 0)
                text.Append($" {Formatters.Count(plan.Conflicts.Count, "song")} skipped: a file with the same name is already there.");
            if (other is not null && !DeviceCopy.IsInsideLibrary(other, _folders))
                addedFolder = true;
            return text.ToString();
        });

        // Folder baru masuk library, lalu library di-scan supaya lagunya muncul (dan dikenali sebagai sudah ada di perangkat)
        if (addedFolder && other is not null)
        {
            App.Database.AddFolder(other);
            App.MainWindow.RefreshFolderItems();
            App.LibraryWatcher.SyncFolders();
        }
        await LibraryScanState.ScanAsync(App.Database);
        if (_drive is { } current)
            await LoadAsync(current);
    }

    /// <summary>Playlist ke perangkat: lagunya yang belum ada atau berbeda dikirim, lalu .m3u-nya ditulis di root perangkat.</summary>
    private async Task SendPlaylistsAsync(DeviceSyncState state, RemovableDrive drive, IReadOnlyList<PlaylistSummary> playlists)
    {
        var lists = playlists.Select(p => (Playlist: p, Tracks: App.Playlists.GetEntries(p.Id).Select(e => e.Track).ToList())).ToList();
        var shrink = ResizeBox.IsChecked == true ? DeviceSender.ShrinkCoverAsync : (Func<byte[], Task<byte[]?>>?)null;
        await RunAsync(async (token, progress) =>
        {
            var byPath = state.Songs.ToDictionary(s => s.Track.FilePath, StringComparer.OrdinalIgnoreCase);
            var needed = lists.SelectMany(l => l.Tracks)
                .Select(t => byPath.GetValueOrDefault(t.FilePath))
                .OfType<DeviceSongState>()
                .Where(s => s.Status is DeviceSongStatus.PcOnly or DeviceSongStatus.NeedsUpdate)
                .DistinctBy(s => s.Track.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var result = await DeviceSync.SendAsync(state, needed, shrink, progress, token);
            var skipped = new HashSet<string>(result.Skipped, StringComparer.OrdinalIgnoreCase);

            int written = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (playlist, tracks) in lists)
            {
                // Nama file yang sama untuk dua playlist ("AC/DC" dan "AC_DC"), di kiriman ini atau yang sudah ada di perangkat
                // dari playlist lain (dilihat dari baris #PLAYLIST-nya): yang ini diberi nomor
                string fileName = PlaylistFiles.SafeFileName(playlist.Name);
                for (int n = 2; !names.Add(fileName) || BelongsToAnother(Path.Combine(drive.Root, fileName + ".m3u"), playlist.Name); n++)
                    fileName = $"{PlaylistFiles.SafeFileName(playlist.Name)} ({n})";

                var entries = tracks
                    .Select(t => byPath.GetValueOrDefault(t.FilePath) is { } song
                        ? song.Status switch
                        {
                            DeviceSongStatus.Synced => new DevicePlaylistEntry(t, song.DevicePath!),
                            DeviceSongStatus.PcOnly or DeviceSongStatus.NeedsUpdate when !skipped.Contains(song.Target) => new DevicePlaylistEntry(t, song.Target),
                            DeviceSongStatus.NeedsUpdate when song.DevicePath is { } stillThere => new DevicePlaylistEntry(t, stillThere),
                            _ => null,
                        }
                        : null)
                    .OfType<DevicePlaylistEntry>()
                    .ToList();
                string text = M3uPlaylist.WriteForDevice(entries, playlist.Name, drive.Root);
                string path = Path.Combine(drive.Root, fileName + ".m3u");
                try
                {
                    await File.WriteAllTextAsync(path + ".tmp", text, new UTF8Encoding(false), token);
                    File.Move(path + ".tmp", path, overwrite: true);
                }
                catch
                {
                    try { File.Delete(path + ".tmp"); } catch (Exception) { } // misalnya playlist yang read-only
                    throw;
                }
                written++;
            }
            return $"{Formatters.Count(written, "playlist")} saved on {drive.ShortName}"
                   + (result.Copied > 0 ? $", with {Formatters.Count(result.Copied, "song")} copied." : ".");
        });
    }

    /// <summary>File .m3u ini milik playlist dengan nama lain (baris #PLAYLIST berbeda), jadi tidak boleh ditimpa.</summary>
    private static bool BelongsToAnother(string path, string name)
    {
        try
        {
            if (!File.Exists(path))
                return false;

            // Tanpa baris #PLAYLIST (dibuat pemutarnya atau aplikasi lain): pemiliknya tidak diketahui, jadi tidak ditimpa
            string? title = M3uPlaylist.ReadTitle(File.ReadAllText(path));
            return title is null || !string.Equals(title, name, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string PlaylistPath(RemovableDrive drive, string name) =>
        Path.Combine(drive.Root, PlaylistFiles.SafeFileName(name) + ".m3u");

    /// <summary>
    /// Menjalankan penyalinan dengan kemajuan di halaman ini dan tombol Cancel, lalu membaca ulang perangkatnya. Hasilnya (atau
    /// error-nya) tampil di bawah.
    /// </summary>
    private async Task RunAsync(Func<CancellationToken, IProgress<DeviceCopyProgress>, Task<string>> work)
    {
        var cts = _workCts = new CancellationTokenSource();
        _busy = true;
        ActionButton.Visibility = SelectAllButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        ProgressPanel.Visibility = Visibility.Visible;
        ResultText.Visibility = Visibility.Collapsed;
        ProgressText.Text = "Starting…";
        ProgressBar.Value = 0;
        UpdateActions();

        var progress = new Progress<DeviceCopyProgress>(p =>
        {
            // Lagu yang hanya dipindah (lihat DeviceSync.SendAsync) tidak punya byte untuk disalin
            ProgressText.Text = p.BytesTotal > 0
                ? $"Copying {p.FileNumber} of {p.FileCount} · {Formatters.FileSize(p.BytesDone)} of {Formatters.FileSize(p.BytesTotal)} · {p.FileName}"
                : $"Moving {p.FileNumber} of {p.FileCount} · {p.FileName}";
            ProgressBar.Value = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.FileCount > 0 ? (double)p.FileNumber / p.FileCount : 0;
        });

        string message;
        try
        {
            message = await Task.Run(() => work(cts.Token, progress));
        }
        catch (OperationCanceledException)
        {
            message = "Stopped. What finished copying stays, and the rest is copied next time.";
        }
        catch (Exception ex)
        {
            message = $"Stopped: {ex.Message}";
        }
        finally
        {
            _busy = false;
            ProgressPanel.Visibility = Visibility.Collapsed;
            CancelButton.Visibility = Visibility.Collapsed;
            ActionButton.Visibility = SelectAllButton.Visibility = Visibility.Visible;
        }

        ShowResult(message);
        if (_drive is { } drive && _tab != Tab.DeviceOnly)
            await LoadAsync(drive);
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
        UpdateActions();
    }

    private static long? FreeSpace(RemovableDrive drive)
    {
        try
        {
            return new DriveInfo(drive.Root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
