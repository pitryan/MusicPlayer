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

namespace MusicPlayer.Pages;

/// <summary>Lagu yang dicari di MusicBrainz, petunjuk pencarian dari tag-nya, dan apakah editornya dibuka dari halaman album.</summary>
public sealed record MusicBrainzRequest(IReadOnlyList<string> Paths, string Album, string Artist, bool FromAlbum);

/// <summary>Mencari rilis di MusicBrainz, mencocokkan file dengan lagu-lagunya, lalu menulis tag-nya seperti Picard.</summary>
public sealed partial class MusicBrainzPage : Page, IUnsavedChanges
{
    // Juga dipakai Library Health saat mengisi credits dan genre yang kosong dari MusicBrainz
    internal const string EnglishNamesSetting = "MusicBrainzEnglishNames";
    internal const string GenresSetting = "MusicBrainzGenres";
    private const string MoveFilesSetting = "MusicBrainzMoveFiles";
    private const int PreviewCoverSize = 500;
    private const int SavedCoverSize = 1200; // cukup tajam untuk layar penuh, tanpa membuat file jauh lebih besar

    /// <summary>Library untuk merencanakan pemindahan: folder, lagu dengan tag album artist-nya, romaji tersimpan dan di perangkat.</summary>
    private sealed record LibrarySnapshot(
        IReadOnlyList<string> Folders,
        List<OrganizeTrack> Tracks,
        Dictionary<string, ArtistRomaji> Romaji,
        IReadOnlyDictionary<string, string> DeviceRomaji);

    private MusicBrainzRequest _request = new([], "", "", false);
    private List<MatchFile> _files = [];
    private MbRelease? _release;
    private IReadOnlyList<TrackMatch> _matches = [];
    private CancellationTokenSource? _cts;
    private bool _saving;
    private bool _saved;
    private bool _loadingOptions;
    private bool _loadingRelease;
    private bool _coverAvailable;

    // Cover pratinjau (500 px) rilis yang dipilih: dipakai kalau cover besar gagal diunduh saat Save
    private byte[]? _previewCover;

    // Dibaca sekali, baru saat pemindahan dipakai (membaca tag seluruh library butuh beberapa detik)
    private Task<LibrarySnapshot>? _library;
    private int _moveVersion;

    // Pratinjau pemindahan: path lama → path baru yang ditunjukkan ke pengguna. Null kalau belum selesai atau gagal; Save
    // hanya memindah yang ada di sini.
    private Dictionary<string, string>? _previewMoves;
    private bool _previewRunning;

    // Ada file yang (mungkin) sudah dipindah: path di halaman ini usang, jadi Save tidak boleh dipakai lagi
    private bool _moved;
    private IReadOnlyList<Track> _savedTracks = [];

    public MusicBrainzPage()
    {
        InitializeComponent();
        Animations.AttachVisibilityFade(PreviewPanel);
    }

    /// <summary>
    /// Sudah memilih rilis yang cocok dengan minimal satu lagu, tapi tag-nya belum ditulis. Sekadar mencari belum
    /// dihitung sebagai perubahan.
    /// </summary>
    public bool HasUnsavedChanges => !_saving && !_saved && _release is not null && _matches.Any(m => m.Track is not null);

    /// <summary>Termasuk mengunduh cover dari MusicBrainz sebelum tag-nya ditulis.</summary>
    public bool IsSaving => _saving;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not MusicBrainzRequest request)
            return;

        _request = request;
        SubtitleText.Text = Formatters.Count(request.Paths.Count, "song");
        AlbumBox.Text = MusicBrainzTagger.SearchTitle(request.Album);
        ArtistBox.Text = request.Artist;
        _loadingOptions = true;
        EnglishNamesBox.IsChecked = AppSettings.Get(EnglishNamesSetting, true);
        MoveFilesBox.IsChecked = AppSettings.Get(MoveFilesSetting, true);
        GenresBox.IsChecked = AppSettings.Get(GenresSetting, true);
        _loadingOptions = false;
        if (MoveFilesBox.IsChecked == true)
            _ = LibraryAsync(); // dibaca sambil pengguna memilih rilis

        // Nomor, judul, dan durasi setiap file, untuk mencocokkannya dengan lagu di rilis
        _files = await Task.Run(() => request.Paths.Select(path =>
        {
            try
            {
                var values = TagEditor.Read(path);
                return new MatchFile(path, Number(values.Get("discnumber")), Number(values.Get("tracknumber")), values.Get("title"), values.Duration)
                {
                    Isrc = values.Get("isrc"),
                };
            }
            catch (Exception)
            {
                return new MatchFile(path, null, null, Path.GetFileNameWithoutExtension(path), TimeSpan.Zero);
            }
        }).ToList());

        if (AlbumBox.Text.Length > 0)
            await SearchAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _cts?.Cancel();
    }

    private static int? Number(string text) => int.TryParse(text, out int number) && number > 0 ? number : null;

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

    private async void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
            await SearchAsync();
    }

    private CancellationToken Restart()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    private async Task SearchAsync()
    {
        string album = AlbumBox.Text.Trim();
        if (album.Length == 0)
        {
            ShowMessage("Type an album title to search for.");
            return;
        }

        var token = Restart();
        SetBusy(true);
        ShowMessage(null);
        // Rilis yang dipilih sebelumnya tidak berlaku lagi: Save baru bisa dipakai setelah memilih dari hasil yang baru
        _release = null;
        _matches = [];
        _moveVersion++;
        _previewMoves = null;
        _previewRunning = false;
        PreviewPanel.Visibility = Visibility.Collapsed;
        SaveButton.IsEnabled = false;
        try
        {
            var results = await App.MusicBrainz.SearchReleasesAsync(album, ArtistBox.Text.Trim(), token);
            // Paling cocok dulu; skor sama: yang jumlah lagunya paling dekat dengan jumlah file
            ResultsList.ItemsSource = results
                .OrderByDescending(r => r.Score)
                .ThenBy(r => Math.Abs(r.TrackCount - _files.Count))
                .Select(r => new MbResultItem(r))
                .ToList();
            if (results.Count == 0)
                ShowMessage("No releases found. Try a shorter album title, or leave Artist empty.");
            else
                ShowMessage("Choose the release that matches your files: same number of tracks, format, and country.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            ShowMessage($"Couldn't reach MusicBrainz ({ex.Message}). Check your internet connection, then search again.");
        }
        finally
        {
            if (!token.IsCancellationRequested)
                SetBusy(false);
        }
    }

    private async void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is not MbResultItem item)
            return;

        var token = Restart();
        SetBusy(true);
        _loadingRelease = true;
        SaveButton.IsEnabled = false;
        try
        {
            var release = await App.MusicBrainz.GetReleaseAsync(item.Release.Id, token);
            _release = release;
            _matches = MusicBrainzTagger.Match(_files, release);
            ShowPreview(release);
            _ = UpdateMovePreviewAsync();

            ReleaseCover.Source = null;
            _previewCover = null;
            var cover = release.HasFrontCover ? await App.MusicBrainz.GetFrontCoverAsync(release.Id, PreviewCoverSize, token) : null;
            _previewCover = cover;
            if (cover is not null)
                ReleaseCover.Source = await CoverImageLoader.FromBytesAsync(cover, 280);
            _coverAvailable = cover is not null;
            CoverArtBox.IsEnabled = _coverAvailable && !_saving;
            CoverArtBox.IsChecked = cover is not null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            ShowMessage($"Couldn't load this release from MusicBrainz ({ex.Message}). Try again in a moment.");
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                _loadingRelease = false;
                SetBusy(false);
                UpdateSaveButton();
            }
        }
    }

    /// <summary>
    /// Save bisa dipakai setelah rilis dan cover-nya dimuat, ada lagu yang cocok, dan pratinjau pemindahan sudah selesai
    /// (supaya yang dipindah selalu yang sudah ditunjukkan). Tidak lagi setelah ada file yang dipindah.
    /// </summary>
    private void UpdateSaveButton() =>
        SaveButton.IsEnabled = !_saving && !_moved && !_loadingRelease && !_previewRunning
                               && _release is not null && _matches.Any(m => m.Track is not null);

    /// <summary>Pilihan dan pencarian dikunci selama menyimpan: yang disimpan dan dipindah adalah yang dipilih saat Save.</summary>
    private void SetOptionsEnabled(bool enabled)
    {
        EnglishNamesBox.IsEnabled = MoveFilesBox.IsEnabled = GenresBox.IsEnabled = ResultsList.IsEnabled = enabled;
        AlbumBox.IsEnabled = ArtistBox.IsEnabled = SearchButton.IsEnabled = enabled;
        CoverArtBox.IsEnabled = enabled && _coverAvailable;
    }

    private void ShowPreview(MbRelease release)
    {
        PreviewPanel.Visibility = Visibility.Visible;
        ReleaseTitleText.Text = release.Title;
        ReleaseArtistText.Text = MusicBrainzTagger.CreditText(release.Credits, preferEnglishNames: false, sort: false);
        ReleaseDetailsText.Text = new MbResultItem(release).DetailsText;

        int matched = _matches.Count(m => m.Track is not null);
        MatchSummaryText.Text = matched == _files.Count
            ? $"All {Formatters.Count(matched, "song")} matched"
            : $"{matched} of {Formatters.Count(_files.Count, "song")} matched";
        ShowMatches(null);
    }

    /// <summary>Pasangan file dengan lagunya, dan tempat setiap file setelah disimpan kalau file-nya ikut dipindah.</summary>
    private void ShowMatches(IReadOnlyDictionary<string, string>? moveTexts)
    {
        MatchList.ItemsSource = _matches.Select(m => new MbMatchRow(
            Path.GetFileName(m.Path),
            m.Track is { } track
                ? $"{m.Medium!.Position}.{track.Position}  {track.Title}{(track.LengthMs is { } ms ? $" ({Formatters.Time(TimeSpan.FromMilliseconds(ms))})" : "")}"
                : "No match – this song won't be changed",
            m.Track is not null,
            moveTexts?.GetValueOrDefault(m.Path))).ToList();
    }

    // ── Memindah file (seperti "Move files" di Picard) ─────────────

    private void MoveFiles_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingOptions)
            return;
        AppSettings.Set(MoveFilesSetting, MoveFilesBox.IsChecked == true);
        _ = UpdateMovePreviewAsync();
    }

    // Nama artis dalam bahasa Inggris atau aslinya menentukan folder artisnya
    private void EnglishNames_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingOptions)
            _ = UpdateMovePreviewAsync();
    }

    /// <summary>Library dibaca sekali per halaman; kalau gagal, dicoba lagi saat dibutuhkan berikutnya.</summary>
    private Task<LibrarySnapshot> LibraryAsync()
    {
        if (_library is { IsFaulted: false, IsCanceled: false } loaded)
            return loaded;
        return _library = Task.Run(() =>
        {
            var (folders, tracks) = OrganizeRunner.ReadLibrary(null, CancellationToken.None);
            return new LibrarySnapshot(folders, tracks, OrganizeRunner.KnownRomaji(), OrganizeRunner.ReadDeviceRomaji(folders));
        });
    }

    /// <summary>
    /// Rencana Organize Files untuk lagu-lagu di <paramref name="changed"/> (dengan tag barunya), di antara seluruh library.
    /// Romaji artis yang belum punya hasil MusicBrainz di database diambil dari kredit rilis ini (yang membawa alias artisnya).
    /// </summary>
    private static OrganizePlan PlanMoves(LibrarySnapshot library, IReadOnlyDictionary<string, OrganizeTrack> changed, RomajiNames romaji)
    {
        var tracks = library.Tracks.Select(t => changed.GetValueOrDefault(t.FilePath) ?? t).ToList();
        var known = tracks.Select(t => t.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        tracks.AddRange(changed.Values.Where(t => !known.Contains(t.FilePath))); // misalnya baru ditemukan scan setelah library dibaca
        return LibraryOrganizer.Plan(tracks, romaji, t => changed.ContainsKey(t.FilePath));
    }

    /// <summary>Romaji untuk rencana ini, disalin di UI thread (library.Romaji diubah di sana setelah memindah).</summary>
    private static RomajiNames RomajiFor(LibrarySnapshot library, MbRelease release)
    {
        var found = ReleaseRomaji(release);
        return OrganizeRunner.Romaji(library.Romaji, library.DeviceRomaji,
            (name, _) => found.TryGetValue(name.Trim(), out var value) ? value.Romaji : null);
    }

    private static IReadOnlyDictionary<string, (string Romaji, string Mbid)> ReleaseRomaji(MbRelease release) =>
        ArtistRomajiFinder.FromCredits(release.Credits.Concat(release.Media.SelectMany(m => m.Tracks).SelectMany(t => t.Credits)));

    /// <summary>
    /// Menunjukkan ke mana file-file yang cocok akan dipindah setelah disimpan, dengan tag yang akan ditulis. Dipanggil
    /// setiap kali rilis atau pilihan berubah; hasil yang sudah usang dibuang.
    /// </summary>
    private async Task UpdateMovePreviewAsync()
    {
        int version = ++_moveVersion;
        _previewMoves = null;
        if (MoveFilesBox.IsChecked != true || _release is not { } release || !_matches.Any(m => m.Track is not null))
        {
            _previewRunning = false;
            MoveSummaryText.Visibility = Visibility.Collapsed;
            if (_release is not null)
                ShowMatches(null);
            UpdateSaveButton();
            return;
        }

        _previewRunning = true;
        UpdateSaveButton();
        MoveSummaryText.Text = "Checking your library…";
        MoveSummaryText.Visibility = Visibility.Visible;
        bool english = EnglishNamesBox.IsChecked == true;
        var tags = _matches.Where(m => m.Track is not null)
            .Select(m => (m.Path, Tags: (IReadOnlyDictionary<string, string>)MusicBrainzTagger.BuildTags(release, m.Medium!, m.Track!, english)))
            .ToList();
        OrganizePlan plan;
        LibrarySnapshot library;
        int outside;
        try
        {
            library = await LibraryAsync();
            if (version != _moveVersion)
                return;
            var romaji = RomajiFor(library, release);
            (plan, outside) = await Task.Run(() => PlanPreview(library, tags, romaji));
        }
        catch (Exception ex)
        {
            if (version == _moveVersion)
            {
                _previewRunning = false;
                MoveSummaryText.Text = $"Couldn't check your library, so the files won't be moved: {ex.Message}";
                UpdateSaveButton();
            }
            return;
        }
        if (version != _moveVersion)
            return;

        _previewMoves = plan.Moves.ToDictionary(m => m.Source, m => m.Target, StringComparer.OrdinalIgnoreCase);
        _previewRunning = false;
        UpdateSaveButton();
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var move in plan.Moves)
            texts[move.Source] = "→ " + Path.GetFileName(move.Target);
        foreach (var skip in plan.Skipped)
            texts[skip.Source] = "Stays where it is";
        ShowMatches(texts);
        MoveSummaryText.Text = DescribePlan(plan, outside, library.Folders);
    }

    /// <summary>
    /// Rencana pratinjau: setiap file yang cocok dengan tag yang akan ditulis. File di folder library yang belum ada di
    /// database (misalnya belum di-scan) ikut direncanakan, karena Save juga akan memindahnya. Mengembalikan juga berapa
    /// file yang di luar folder library.
    /// </summary>
    private static (OrganizePlan Plan, int Outside) PlanPreview(LibrarySnapshot library,
        IReadOnlyList<(string Path, IReadOnlyDictionary<string, string> Tags)> tags, RomajiNames romaji)
    {
        var folders = library.Folders.Select(LibraryPaths.NormalizeFolder).ToList();
        var byPath = library.Tracks.ToDictionary(t => t.FilePath, StringComparer.OrdinalIgnoreCase);
        var changed = new Dictionary<string, OrganizeTrack>(StringComparer.OrdinalIgnoreCase);
        int outside = 0;
        foreach (var (path, values) in tags)
        {
            if (OrganizeRunner.LibraryFolderOf(path, folders) is not { } folder)
            {
                outside++;
                continue;
            }
            var track = byPath.GetValueOrDefault(path) ?? LibraryOrganizer.WithArtistTags(new OrganizeTrack(path, folder));
            changed[path] = track.WithTags(values);
        }
        return (PlanMoves(library, changed, romaji), outside);
    }

    /// <summary>Ringkasan rencana: folder tujuan, yang sudah di tempatnya, yang dilewati, dan artis tanpa romaji.</summary>
    private static string DescribePlan(OrganizePlan plan, int outsideLibrary, IReadOnlyList<string> folders)
    {
        var parts = new List<string>();
        var targetFolders = plan.Moves.Select(m => Path.GetDirectoryName(m.Target) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (targetFolders.Count == 1)
            parts.Add($"Files move to {OrganizeRunner.Relative(targetFolders[0], folders)}.");
        else if (targetFolders.Count > 1)
            parts.Add($"Files move to {targetFolders.Count} folders, such as {OrganizeRunner.Relative(targetFolders[0], folders)}.");
        if (plan.Moves.Count == 0 && plan.Skipped.Count == 0 && plan.Unchanged > 0)
            parts.Add("The files are already in the right place.");
        if (plan.Skipped.Count > 0)
            parts.Add($"{Formatters.Count(plan.Skipped.Count, "song")} will stay where they are: {OrganizeRunner.Describe(plan.Skipped[0].Problem)}");
        if (outsideLibrary > 0)
            parts.Add($"{Formatters.Count(outsideLibrary, "song")} aren't in a library folder and will stay where they are.");
        foreach (var artist in plan.Artists.Where(a => a.NeedsRomaji && a.Romaji is null && a.Source != RomajiSource.User))
            parts.Add($"No romaji found for {artist.Name}, so its folder uses only that name. You can add one in Organize Files.");
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Setelah tag ditulis: memindah lagu-lagu yang baru disimpan ke tempat barunya, dengan tag yang benar-benar ada di file,
    /// tapi hanya yang tempat barunya sama dengan yang ditunjukkan di pratinjau (<paramref name="previewMoves"/>). Mengembalikan
    /// catatan untuk pengguna (null kalau semuanya lancar atau tidak ada yang perlu dipindah), dan apakah ada file yang pindah.
    /// </summary>
    private async Task<(string? Note, bool Moved)> MoveSavedAsync(MbRelease release, IReadOnlyList<Track> saved,
        IReadOnlyDictionary<string, string> previewMoves)
    {
        _moveVersion++; // pratinjau tidak mengubah tampilan lagi
        LibrarySnapshot library;
        OrganizePlan plan;
        try
        {
            ShowMessage("Checking where the files go…");
            library = await LibraryAsync();
            var folders = library.Folders.Select(LibraryPaths.NormalizeFolder).ToList();
            var changed = await Task.Run(() => saved
                .Select(t => (Track: t, Folder: OrganizeRunner.LibraryFolderOf(t.FilePath, folders)))
                .Where(x => x.Folder is not null && File.Exists(x.Track.FilePath))
                .Select(x => LibraryOrganizer.WithArtistTags(OrganizeTrack.From(x.Track, x.Folder!)))
                .ToDictionary(t => t.FilePath, StringComparer.OrdinalIgnoreCase));
            if (changed.Count == 0)
                return (null, false); // di luar folder library: pratinjaunya sudah mengatakan file-nya tetap di tempatnya
            var romaji = RomajiFor(library, release);
            plan = await Task.Run(() => PlanMoves(library, changed, romaji));
        }
        catch (Exception ex)
        {
            return ($"The tags were saved, but the files weren't moved: couldn't check your library ({ex.Message}).", false);
        }

        var moves = plan.Moves
            .Where(m => previewMoves.TryGetValue(m.Source, out string? shown) && string.Equals(shown, m.Target, StringComparison.Ordinal))
            .ToList();
        int notAsShown = plan.Moves.Count - moves.Count;
        string? planNote = Join(
            plan.Skipped.Count > 0
                ? $"{Formatters.Count(plan.Skipped.Count, "song")} stayed where they are: {OrganizeRunner.Describe(plan.Skipped[0].Problem)}"
                : null,
            notAsShown > 0
                ? $"{Formatters.Count(notAsShown, "song")} stayed where they are because their new place isn't the one shown before saving. Check them in Organize Files."
                : null);
        if (moves.Count == 0)
            return (planNote, false);

        // Scan yang sedang berjalan membaca daftar file lama: ditunggu sampai selesai. Scan yang ditahan berarti Organize Files
        // sedang berjalan di halamannya sendiri.
        while (LibraryScanState.IsRunning)
        {
            ShowMessage("Waiting for the library scan to finish…");
            await LibraryScanState.ScanAsync(App.Database);
        }
        if (LibraryScanState.IsPaused)
            return ("The tags were saved, but the files weren't moved because Organize Files is busy. Organize them there when it's done.", false);
        if (await OrganizeRunner.FinishEarlierRunAsync() is { } earlier)
            return ($"The tags were saved, but the files weren't moved. {earlier}".TrimEnd(), false);
        if (LibraryScanState.IsRunning || LibraryScanState.IsPaused)
            return ("The tags were saved, but the files weren't moved because the library is busy. Organize them in Organize Files.", false);

        RememberReleaseRomaji(plan, library, release);
        ShowMessage($"Moving {Formatters.Count(moves.Count, "song")}…");
        _moved = true; // dari sini path di halaman ini bisa sudah usang, juga kalau ada error
        var outcome = await OrganizeRunner.ApplyAsync(moves, library.Folders, null, CancellationToken.None);
        if (outcome.Error is { } error)
            return ($"The tags were saved, but moving the files stopped: {error} Songs that were already moved keep their new names.", true);

        var result = outcome.Result!;
        bool problems = result.Failed.Count > 0 || result.LyricsLeft.Count > 0;
        return (Join(problems ? OrganizeRunner.Describe(result) : null, planNote), result.Moved.Count > 0);
    }

    private static string? Join(params string?[] parts)
    {
        string text = string.Join(" ", parts.OfType<string>());
        return text.Length > 0 ? text : null;
    }

    /// <summary>
    /// Romaji yang diambil dari kredit rilis disimpan seperti hasil pencarian Organize Files, supaya halaman itu memakai nama
    /// folder yang sama dan tidak memindah lagunya lagi.
    /// </summary>
    private static void RememberReleaseRomaji(OrganizePlan plan, LibrarySnapshot library, MbRelease release)
    {
        var fromRelease = ReleaseRomaji(release);
        foreach (var artist in plan.Artists.Where(a => a.Source == RomajiSource.MusicBrainz))
        {
            if (library.Romaji.TryGetValue(artist.Name, out var row) && row.MusicBrainz is not null)
                continue; // sudah tersimpan
            if (!fromRelease.TryGetValue(artist.Name.Trim(), out var found))
                continue;
            try
            {
                App.Database.SaveMusicBrainzRomaji(artist.Name, found.Mbid, found.Romaji, DateTime.UtcNow);
                library.Romaji[artist.Name] = new ArtistRomaji(artist.Name, found.Mbid, found.Romaji, DateTime.UtcNow, row?.User);
            }
            catch (Exception)
            {
                // Database tidak bisa ditulis: nama folder-nya tetap sama, Organize Files mencarinya lagi nanti
            }
        }
    }

    // Setelah tag tersimpan (dan mungkin file-nya pindah), editor di belakang halaman ini sudah usang: ikut dilewati
    private void Cancel_Click(object sender, RoutedEventArgs e) => Leave(_saved ? _savedTracks : null);

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || _moved || _release is not { } release)
            return;

        bool english = EnglishNamesBox.IsChecked == true;
        AppSettings.Set(EnglishNamesSetting, english);
        bool genres = GenresBox.IsChecked == true;
        AppSettings.Set(GenresSetting, genres);
        // Ditentukan sekarang: yang dipindah adalah yang ditunjukkan pratinjau saat Save ditekan (null kalau pratinjau gagal)
        bool moveFiles = MoveFilesBox.IsChecked == true;
        var previewMoves = moveFiles ? _previewMoves : null;
        var edits = _matches
            .Where(m => m.Track is not null)
            .Select(m => (m.Path, (IReadOnlyDictionary<string, string>)MusicBrainzTagger.BuildTags(release, m.Medium!, m.Track!, english, genres)))
            .ToList();

        _saving = true;
        SetBusy(true);
        SetOptionsEnabled(false);
        SaveButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        bool leave = false;
        try
        {
            IReadOnlyList<TagPicture>? pictures = null;
            string? coverNote = null;
            if (CoverArtBox.IsChecked == true)
            {
                byte[]? cover;
                try
                {
                    ShowMessage("Downloading the cover…");
                    cover = await App.MusicBrainz.GetFrontCoverAsync(release.Id, SavedCoverSize, CancellationToken.None);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    // Cover Art Archive kadang lambat sekali: tag tetap disimpan, dengan cover pratinjau kalau ada
                    cover = _previewCover;
                    coverNote = cover is null
                        ? "The cover couldn't be downloaded, so the songs keep their current cover."
                        : "The full-size cover didn't download in time, so the smaller 500 px cover was saved. You can replace it later with Change Artwork.";
                }
                if (cover is not null)
                    pictures = [new TagPicture(TagLib.PictureType.FrontCover, "image/jpeg", cover)];
            }

            // Cover dari MusicBrainz menggantikan cover depan saja; cover belakang dan gambar lain di file tetap
            var result = await App.TagEdits.SaveEachAsync(edits, pictures, frontCoverOnly: true);
            _savedTracks = result.Saved;

            // Seperti "Move files" di Picard: lagu yang tersimpan pindah ke folder dan nama barunya
            (string? Note, bool Moved) move = (null, false);
            if (moveFiles && result.Saved.Count > 0)
            {
                move = previewMoves is null
                    ? ("The tags were saved, but the files weren't moved because their new place couldn't be checked.", false)
                    : await MoveSavedAsync(release, result.Saved, previewMoves);
            }

            string? failedText = result.Failed.Count == 0
                ? null
                : $"Couldn't save {result.Failed.Count} of {edits.Count} songs: "
                  + string.Join("; ", result.Failed.Select(f => $"{Path.GetFileName(f.Path)} ({f.Error})"));

            // Setelah ada file yang pindah, path di halaman ini sudah usang: hasilnya ditunjukkan lalu halaman ditinggalkan
            if (failedText is null || move.Moved || _moved)
            {
                _saved = true;
                leave = true;
                if (Join(failedText, coverNote, move.Note) is { } note)
                {
                    // Dialog lain masih terbuka (misalnya "Still saving" saat pengguna mencoba pergi): pesannya tetap di
                    // halaman ini supaya terbaca; Cancel lalu kembali seperti setelah menyimpan
                    if (Dialogs.IsAnyOpen)
                    {
                        ShowMessage(note);
                        leave = false;
                    }
                    else
                    {
                        await Dialogs.ShowMessageAsync(failedText is null ? "Tags Saved" : "Some Songs Weren't Saved", note);
                    }
                }
                return;
            }

            ShowMessage(Join(failedText, coverNote, move.Note));
        }
        catch (Exception ex)
        {
            ShowMessage(_moved
                ? $"The tags were saved and the files were moved, but something went wrong afterwards: {ex.Message}"
                : $"Couldn't save: {ex.Message}");
        }
        finally
        {
            if (_moved)
                _saved = true;
            _saving = false;
            SetBusy(false);
            SetOptionsEnabled(!_moved);
            CancelButton.IsEnabled = true;
            UpdateSaveButton();
            // Pengguna sudah pindah halaman selama menyimpan (misalnya tombol back mouse): jangan ikut mundur dari
            // halaman barunya atau mengubah riwayatnya
            if (leave && ReferenceEquals(Frame.Content, this))
                Leave(_savedTracks);
        }
    }

    /// <summary>
    /// Setelah menyimpan, editor tag di belakang halaman ini sudah usang, jadi ikut dilewati: kembali ke album (dengan
    /// data barunya) kalau dibuka dari halaman album, atau ke halaman sebelum editor. Cancel kembali ke editor.
    /// </summary>
    private void Leave(IReadOnlyList<Track>? saved)
    {
        if (saved is null)
        {
            if (Frame.CanGoBack)
                Frame.GoBack();
            return;
        }

        var history = Frame.BackStack;
        if (_request.FromAlbum && saved.Count > 0 && App.Database.FindAlbum(saved[0]) is { } album)
        {
            Frame.Navigate(typeof(AlbumDetailPage), album, Animations.DrillIn);
            while (history.Count > 0 && (history[^1].SourcePageType == typeof(MusicBrainzPage) || history[^1].SourcePageType == typeof(TagEditorPage)))
                history.RemoveAt(history.Count - 1);
            if (history.Count > 0 && history[^1].SourcePageType == typeof(AlbumDetailPage))
                history.RemoveAt(history.Count - 1);
            return;
        }

        if (history.Count > 0 && history[^1].SourcePageType == typeof(TagEditorPage))
            history.RemoveAt(history.Count - 1);
        if (Frame.CanGoBack)
            Frame.GoBack();
        else
            Frame.Navigate(typeof(SongsPage), new LibraryVisit());
    }

    private void ResultsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is MbResultItem item)
            item.EnsureCover();
    }

    private void SetBusy(bool busy)
    {
        BusyRing.IsActive = busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SearchButton.IsEnabled = !busy;
    }

    private void ShowMessage(string? text)
    {
        MessageText.Text = text ?? "";
        MessageText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
