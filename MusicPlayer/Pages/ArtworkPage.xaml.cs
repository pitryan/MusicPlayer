using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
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
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace MusicPlayer.Pages;

/// <summary>Lagu yang covernya diganti; FromAlbum untuk judul halamannya (nama album, bukan judul lagu).</summary>
public sealed record ArtworkRequest(IReadOnlyList<Track> Tracks, bool FromAlbum);

/// <summary>Change Artwork: ganti cover saja, dari file atau Cover Art Archive (lihat XAML-nya).</summary>
public sealed partial class ArtworkPage : Page, IUnsavedChanges
{
    private const int PreviewPixels = 640;
    // Cover yang ditanam: ukuran terbesar yang umum di Cover Art Archive; rilis lama kadang hanya punya 500
    private const int EmbedSize = 1200;
    private const int FallbackSize = 500;
    // Thumbnail dimuat beberapa sekaligus, supaya grid cepat terisi tanpa membanjiri Cover Art Archive
    private const int ParallelThumbnails = 4;

    private readonly ObservableCollection<ArtworkItem> _results = [];
    private ArtworkRequest? _request;
    // Cover yang dipilih (asli), dan yang akan ditanam (asli, atau sudah dibuat persegi sesuai pilihan)
    private TagPicture? _sourceCover;
    private TagPicture? _newCover;
    // Cover yang terakhir berhasil disimpan, supaya cover itu tidak lagi dihitung sebagai perubahan
    private TagPicture? _savedCover;
    // Resolusi asli, format, dan ukuran file cover sekarang; null kalau lagunya belum punya cover
    private string? _currentQuality;
    private string? _artworkProblem;
    private CoverShape _appliedShape;
    private bool _showCurrent = true;
    private int _currentVersion;
    private readonly string _defaultMessage;
    private bool _settingShape;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _previewCts;
    private bool _saving;

    public ArtworkPage()
    {
        InitializeComponent();
        Animations.AttachVisibilityFade(ShapePanel);
        ResultsGrid.ItemsSource = _results;
        _defaultMessage = MessageText.Text;
    }

    /// <summary>Cover baru sudah dipilih (dari file atau MusicBrainz) tapi belum disimpan.</summary>
    public bool HasUnsavedChanges => !_saving && _newCover is not null && !ReferenceEquals(_newCover, _savedCover);

    public bool IsSaving => _saving;

    private bool CanSave => HasUnsavedChanges && _previewCts is null && _request is { Tracks.Count: > 0 };

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _request = e.Parameter as ArtworkRequest;
        if (_request is not { Tracks.Count: > 0 } request)
        {
            _request = null;
            SetEditorEnabled(false);
            TitleText.Text = "No songs selected";
            MessageText.Text = "Return to the library and choose a song or album.";
            return;
        }

        SetEditorEnabled(true);

        var first = request.Tracks[0];
        string albumArtist = first.AlbumArtist ?? first.DisplayArtist;
        TitleText.Text = request.FromAlbum ? first.DisplayAlbum : first.DisplayTitle;
        TargetText.Text = request.FromAlbum
            ? $"{albumArtist} · {Formatters.Count(request.Tracks.Count, "song")}"
            : $"{first.DisplayArtist} — {first.DisplayAlbum}";
        AlbumBox.Text = first.Album ?? "";
        ArtistBox.Text = first.AlbumArtist ?? first.Artist ?? "";

        _ = ShowCurrentAsync(first);
        _ = SearchAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _request = null;
        _currentVersion++;
        _searchCts?.Cancel();
        _previewCts?.Cancel();
    }

    private async Task ShowCurrentAsync(Track track)
    {
        int version = ++_currentVersion;
        // Dibaca langsung dari file, bukan lewat CoverCache: resolusi aslinya ada di file gambarnya, sedangkan pratinjau
        // hanya didekode selebar PreviewPixels
        var (data, problem) = await Task.Run(() =>
        {
            byte[]? bytes = CoverArt.TryRead(track.FilePath);
            string? error = null;
            if (bytes is null && System.IO.Path.GetExtension(track.FilePath).Equals(".flac", StringComparison.OrdinalIgnoreCase))
            {
                try { TagEditor.Read(track.FilePath); }
                catch (Exception ex) { error = ex.Message; }
            }
            return (bytes, error);
        });
        if (version != _currentVersion)
            return;
        var current = data is null ? null : await CoverImageLoader.FromBytesAsync(data, PreviewPixels);
        if (version != _currentVersion)
            return;
        _artworkProblem = problem;
        _currentQuality = current is null ? null : Formatters.ImageQuality(data!);
        if (!_showCurrent)
        {
            // Sudah ada cover baru yang dipilih selama cover lama dimuat: pratinjaunya tetap, hanya keterangannya ditambah
            SetPreviewSize(PreviewSize.Text);
            return;
        }
        PreviewImage.Source = current;
        PreviewCaption.Text = problem is not null ? "Artwork unavailable" : (current is null ? "No artwork yet" : "Current artwork");
        SetPreviewSize(_currentQuality ?? "", isCurrent: true);
        ShapePanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Baris ukuran di bawah pratinjau. Kualitas cover sekarang pindah ke barisnya sendiri begitu pratinjau menampilkan
    /// gambar lain, supaya tetap bisa dibandingkan dengan cover barunya.
    /// </summary>
    private void SetPreviewSize(string text, bool isCurrent = false)
    {
        PreviewSize.Text = text;
        CurrentInfo.Text = _artworkProblem ?? (_currentQuality is null ? "" : $"Current artwork: {_currentQuality}");
        CurrentInfo.Visibility = _artworkProblem is not null || (_currentQuality is not null && !isCurrent)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    // ── Cover Art Archive ────────────────────────────────────

    private void Search_Click(object sender, RoutedEventArgs e) => _ = SearchAsync();

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            _ = SearchAsync();
        }
    }

    private async Task SearchAsync()
    {
        if (_saving || _request is null)
            return;
        _searchCts?.Cancel();
        _searchCts = null;
        // Hasil pencarian lama akan hilang. Jangan terapkan unduhan yang belum menjadi pratinjau.
        if (ResultsGrid.SelectedItem is ArtworkItem && _sourceCover is null && _previewCts is { } download)
        {
            download.Cancel();
            EndPreview(download);
            PreviewCaption.Text = "Choose artwork to preview.";
        }
        _results.Clear();

        string album = AlbumBox.Text.Trim();
        string artist = ArtistBox.Text.Trim();
        if (album.Length == 0)
        {
            SetBusy(SearchRing, false);
            SearchStatus.Text = "Type an album title to search MusicBrainz.";
            return;
        }

        using var cts = _searchCts = new CancellationTokenSource();
        SearchStatus.Text = "Searching MusicBrainz…";
        SetBusy(SearchRing, true);
        try
        {
            var releases = await App.MusicBrainz.SearchReleasesAsync(album, artist, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            var items = ArtworkCandidate.From(releases).Select(c => new ArtworkItem(c)).ToList();
            foreach (var item in items)
                _results.Add(item);
            SearchStatus.Text = items.Count == 0 ? "" : "Loading covers…";

            // Hasil pencarian tidak menyebut ada tidaknya cover: rilis yang ternyata tidak punya cover disembunyikan
            using var gate = new SemaphoreSlim(ParallelThumbnails);
            await Task.WhenAll(items.Select(async item =>
            {
                await gate.WaitAsync(cts.Token);
                try
                {
                    if (!await item.LoadThumbnailAsync(cts.Token) && !cts.IsCancellationRequested)
                        _results.Remove(item);
                }
                catch (Exception) when (!cts.IsCancellationRequested)
                {
                    _results.Remove(item);
                }
                finally
                {
                    gate.Release();
                }
            }));

            cts.Token.ThrowIfCancellationRequested();
            SearchStatus.Text = _results.Count == 0
                ? "No artwork found on MusicBrainz. Try a different album title or artist."
                : $"{Formatters.Count(_results.Count, "cover")} from MusicBrainz (Cover Art Archive). Click one to preview it.";
        }
        catch (Exception) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            SearchStatus.Text = $"Couldn't reach MusicBrainz: {ex.Message}";
        }
        finally
        {
            if (_searchCts == cts)
            {
                _searchCts = null;
                SetBusy(SearchRing, false);
            }
        }
    }

    private async void ResultsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_saving || _request is null || ResultsGrid.SelectedItem is not ArtworkItem item)
            return;

        string source = item.Detail.Length > 0 ? $"{item.Title} ({item.Detail})" : item.Title;
        await PreviewAsync(async token =>
            await App.MusicBrainz.GetFrontCoverAsync(item.Candidate.ReleaseId, EmbedSize, token)
            ?? await App.MusicBrainz.GetFrontCoverAsync(item.Candidate.ReleaseId, FallbackSize, token),
            $"From MusicBrainz: {source}", "Downloading artwork…",
            "Couldn't download this artwork. Choose another one.");
    }

    private async void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || _request is not { } request)
            return;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));

            var file = await picker.PickSingleFileAsync();
            if (file is not null && ReferenceEquals(request, _request) && !_saving)
                await PreviewFileAsync(file.Path);
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(request, _request))
                MessageText.Text = $"Couldn't open the image: {ex.Message}";
        }
    }

    internal Task PreviewFileAsync(string path)
    {
        if (_saving || _request is null)
            return Task.CompletedTask;
        ResultsGrid.SelectedItem = null;
        string name = Path.GetFileName(path);
        return PreviewAsync(async token => await File.ReadAllBytesAsync(path, token), $"From file: {name}",
            "Reading artwork…", $"\"{name}\" couldn't be read. Choose a JPEG or PNG file.");
    }

    // File, unduhan dan perubahan bentuk berbagi satu pratinjau. Hanya permintaan
    // terakhir yang boleh mengganti gambar, mematikan indikator atau membuka Save.
    private CancellationTokenSource BeginPreview()
    {
        var previous = _previewCts;
        var current = _previewCts = new CancellationTokenSource();
        previous?.Cancel();
        SaveButton.IsEnabled = false;
        SetBusy(PreviewRing, true);
        MessageText.Text = _defaultMessage;
        return current;
    }

    private void EndPreview(CancellationTokenSource current)
    {
        if (_previewCts != current)
            return;
        _previewCts = null;
        SetBusy(PreviewRing, false);
        SaveButton.IsEnabled = CanSave;
    }

    private async Task PreviewAsync(Func<CancellationToken, Task<byte[]?>> load, string caption,
        string loading, string failure)
    {
        using var cts = BeginPreview();
        _showCurrent = false;
        _sourceCover = _newCover = null;
        PreviewImage.Source = null;
        PreviewCaption.Text = loading;
        SetPreviewSize("");
        ShapePanel.Visibility = Visibility.Collapsed;
        try
        {
            byte[]? bytes = await load(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            // Gunakan jenis gambar sebenarnya, termasuk ketika ekstensi file tidak sesuai.
            string? mime = bytes is null ? null : ImageInfo.Format(bytes) switch
            {
                "PNG" => "image/png",
                "JPEG" => "image/jpeg",
                _ => null
            };
            var image = bytes is null || mime is null ? null : await CoverImageLoader.FromBytesAsync(bytes, PreviewPixels);
            cts.Token.ThrowIfCancellationRequested();
            if (bytes is null || mime is null || image is null)
            {
                PreviewCaption.Text = failure;
                return;
            }
            _sourceCover = _newCover = new TagPicture(TagLib.PictureType.FrontCover, mime, bytes);
            PreviewImage.Source = image;
            PreviewCaption.Text = caption;
            ShowSize(_newCover);
            ResetShape(CoverShape.Original);
            if (ImageInfo.Dimensions(bytes) is { } size && !ImageInfo.IsSquare(size.Width, size.Height))
                ShapePanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
                PreviewCaption.Text = $"{failure} {ex.Message}";
        }
        finally
        {
            if (_previewCts == cts && _newCover is null)
                ResultsGrid.SelectedItem = null; // boleh langsung mencoba pilihan yang sama lagi
            EndPreview(cts);
        }
    }

    private void ResetShape(CoverShape shape)
    {
        _appliedShape = shape;
        _settingShape = true;
        ShapeChoice.SelectedIndex = (int)shape;
        _settingShape = false;
    }

    private void ShowSize(TagPicture cover) => SetPreviewSize(Formatters.ImageQuality(cover.Data)
        + (cover.Data.Length > CoverLimits.PictureTargetBytes && _request?.Tracks.Any(t => CoverLimits.IsFlac(t.FilePath)) == true
            ? " · Saved as a smaller JPEG (under 3 MB), so Windows can play the songs"
            : ""));

    private async void ShapeChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_saving || _settingShape || _request is null || _sourceCover is not { } source || ShapeChoice.SelectedIndex < 0)
            return;

        var shape = (CoverShape)ShapeChoice.SelectedIndex;
        using var cts = BeginPreview();
        try
        {
            var reshaped = await CoverReshaper.ReshapeAsync(source, shape);
            cts.Token.ThrowIfCancellationRequested();
            var image = await CoverImageLoader.FromBytesAsync(reshaped.Data, PreviewPixels);
            cts.Token.ThrowIfCancellationRequested();
            if (image is null)
                throw new InvalidOperationException("the result couldn't be read back");

            _newCover = reshaped;
            _appliedShape = shape;
            PreviewImage.Source = image;
            ShowSize(reshaped);
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                // Pertahankan gambar yang masih terlihat beserta pilihan bentuknya.
                ResetShape(_appliedShape);
                MessageText.Text = $"Couldn't change the artwork shape: {ex.Message}";
            }
        }
        finally
        {
            EndPreview(cts);
        }
    }

    // ── Simpan ───────────────────────────────────────────────

    private void SetEditorEnabled(bool enabled)
    {
        ChooseButton.IsEnabled = ShapeChoice.IsEnabled = ResultsGrid.IsEnabled = enabled;
        ArtistBox.IsEnabled = AlbumBox.IsEnabled = SearchButton.IsEnabled = enabled;
        SaveButton.IsEnabled = enabled && CanSave;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!CanSave || _newCover is not { } cover || _request is not { } request)
            return;

        _saving = true;
        SetEditorEnabled(false);
        CancelButton.IsEnabled = false;
        SetBusy(SavingRing, true);
        try
        {
            var paths = request.Tracks.Select(t => t.FilePath).ToList();
            // Hanya cover depan: informasi lagu dan gambar lain di file tidak disentuh
            var result = await App.TagEdits.SaveAsync(paths, new Dictionary<string, string>(), new[] { cover }, frontCoverOnly: true);
            if (!ReferenceEquals(_request, request))
                return;
            if (result.Failed.Count == 0)
            {
                _savedCover = cover;
                // Pengguna sudah pindah halaman selama menyimpan (misalnya tombol back mouse): jangan ikut mundur dari
                // halaman barunya
                if (Frame is { CanGoBack: true } && ReferenceEquals(Frame.Content, this))
                    Frame.GoBack();
                return;
            }

            MessageText.Text = $"Couldn't save {result.Failed.Count} of {paths.Count} songs: "
                + string.Join("; ", result.Failed.Select(f => $"{Path.GetFileName(f.Path)} ({f.Error})"));
            // Sebagian lagu sudah tersimpan, jadi keterangan cover sekarang dibaca ulang
            _ = ShowCurrentAsync(request.Tracks[0]);
        }
        catch (Exception ex)
        {
            MessageText.Text = $"Couldn't save: {ex.Message}";
        }
        finally
        {
            _saving = false;
            SetEditorEnabled(_request is not null);
            CancelButton.IsEnabled = true;
            SetBusy(SavingRing, false);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
            Frame.GoBack();
    }

    private static void SetBusy(ProgressRing ring, bool busy)
    {
        ring.IsActive = busy;
        ring.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
}
