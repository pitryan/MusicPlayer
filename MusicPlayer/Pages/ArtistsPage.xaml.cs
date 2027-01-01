using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Helpers;
using MusicPlayer.ViewModels;
using MusicPlayer.Library;
using Windows.Foundation;

namespace MusicPlayer.Pages;

/// <summary>
/// Halaman Artists. Parameter navigasi (opsional) adalah nama artis yang langsung dipilih,
/// misalnya saat dibuka dari hasil pencarian.
/// </summary>
public sealed partial class ArtistsPage : Page
{
    // Artis yang terakhir dipilih (nama artis utama)
    private const string SelectedArtistSetting = "ArtistsSelected";

    private List<ArtistItem> _artists = [];
    private List<AlbumBlock> _blocks = [];
    private LibraryVisit _visit = new();
    private ArtistDetailPosition? _invoked;

    public ArtistsPage()
    {
        InitializeComponent();
        Loaded += RestorePosition;
        Header.ViewMenu.Configure("Artists", [(BrowseSort.Artist, "Artist Name")]);
        Header.ViewMenu.Changed += (_, _) => LoadArtistList(_shownArtist);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.Playback.PropertyChanged += Playback_PropertyChanged;
        App.Favourites.Changed += Favourites_Changed;
        App.TagEdits.LibraryChanged += Library_Changed;

        // Kembali dari halaman album: artis yang dipilih dan posisi scroll dipertahankan. Favorit bisa saja berubah
        // selama di halaman lain, jadi bintangnya disamakan lagi.
        var visit = LibraryVisit.From(e.Parameter);
        if (visit == _visit && _artists.Count > 0 && _libraryVersion == App.TagEdits.Version
            && !Header.ViewMenu.Options.OnlyFavourites)
        {
            MarkNowPlaying();
            TrackRow.RefreshFavourites(_blocks.SelectMany(b => b.Rows));
            return;
        }

        // Tag lagu diedit selama di halaman lain: daftar artis dan albumnya dimuat ulang
        _visit = visit;
        _libraryVersion = App.TagEdits.Version;
        Header.ViewMenu.Restore(visit.Options);
        LoadArtistList(visit.SelectedArtist ?? visit.Parameter as string ?? AppSettings.Get(SelectedArtistSetting, ""),
            restoring: visit.SelectedArtist is not null);
    }

    private void LoadArtistList(string requested, bool restoring = false)
    {
        int previous = ArtistList.SelectedIndex;
        _artists = LibraryBrowse.Artists(App.Database.GetArtists(), Header.ViewMenu.Options,
                Header.ViewMenu.Options.OnlyFavourites ? App.Database.GetFavouriteTracks() : [])
            .Select(a => new ArtistItem(a)).ToList();
        ArtistList.ItemsSource = _artists;
        Header.Detail = Formatters.Count(_artists.Count, "artist");
        EmptyState.Visibility = _artists.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailScroller.Visibility = _artists.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Text = Header.ViewMenu.Options.OnlyFavourites ? "No artists with favourite songs" : "No artists yet";
        EmptyDetail.Text = Header.ViewMenu.Options.OnlyFavourites ? "Choose All Items to see every artist." : "Add a music folder in Settings.";

        // Artis yang diminta (Go to Artist), atau artis terakhir yang dipilih: membuka Artists dari sidebar kembali ke
        // artis yang tadi dilihat, bukan ke artis paling atas. Diingat juga setelah aplikasi ditutup.
        var selected = _artists.FirstOrDefault(a =>
                           (requested.Length > 0 || restoring)
                           && string.Equals(a.Summary.Name, requested, StringComparison.OrdinalIgnoreCase))
                       ?? (restoring && previous >= 0 && _artists.Count > 0
                           ? _artists[Math.Min(previous, _artists.Count - 1)] : _artists.FirstOrDefault());

        if (selected is not null)
        {
            ArtistList.SelectedItem = selected; // memicu ArtistList_SelectionChanged
            if (!restoring)
                ArtistList.ScrollIntoView(selected);
        }
        else
        {
            _blocks = [];
            AlbumRepeater.ItemsSource = _blocks;
        }
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        if (e.Cancel || !IsLoaded) return;
        _visit.Capture(ArtistList, Header.ViewMenu);
        var button = FocusManager.GetFocusedElement(XamlRoot) as Button;
        _visit.ArtistDetail = _invoked ?? DetailPosition(button?.Name, button?.Tag);
        _invoked = null;
    }

    private ArtistDetailPosition DetailPosition(string? name, object? item)
    {
        var album = (item as AlbumBlock)?.Summary;
        return new(DetailScroller.VerticalOffset, name, album?.Artist, album?.Title, (item as TrackRow)?.Track.FilePath);
    }

    private void RememberMenu(string name, object? item, MenuFlyout? menu)
    {
        if (menu is null) return;
        _invoked = DetailPosition(name, item);
        menu.Closed += (_, _) => _invoked = null;
    }

    private void RestorePosition(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(Frame?.Content, this)) return;
        var selected = _visit.SelectedArtist;
        _visit.Restore(ArtistList);
        if (_visit.ArtistDetail is not { } saved ||
            !string.Equals(selected, _shownArtist, StringComparison.OrdinalIgnoreCase)) return;
        _visit.ArtistDetail = null;
        DetailScroller.ChangeView(null, Math.Min(saved.Offset, DetailScroller.ScrollableHeight), null, true);
        DetailScroller.UpdateLayout();
        DetailButton(saved)?.Focus(FocusState.Programmatic);
    }

    private Button? DetailButton(ArtistDetailPosition saved)
    {
        if (saved.Button == nameof(ArtistNameButton)) return ArtistNameButton;
        if (saved.Button == nameof(ArtistMoreButton)) return ArtistMoreButton;
        if (saved.Button is not ("RowMoreButton" or "AlbumMoreButton" or "AlbumTitleButton")) return null;
        bool SameRow(TrackRow row) => string.Equals(row.Track.FilePath, saved.FilePath, StringComparison.OrdinalIgnoreCase);
        int index = _blocks.FindIndex(b => saved.FilePath is not null ? b.Rows.Any(SameRow)
            : b.Summary.Title == saved.Album && b.Summary.Artist == saved.Artist);
        if (index < 0 || AlbumRepeater.TryGetElement(index) is not FrameworkElement block) return null;
        if (saved.FilePath is null) return block.FindName(saved.Button) as Button;
        if (block.FindName("AlbumRows") is ItemsControl rows &&
            rows.ContainerFromItem(_blocks[index].Rows.First(SameRow)) is DependencyObject container &&
            VisualTreeHelper.GetChildrenCount(container) > 0 && VisualTreeHelper.GetChild(container, 0) is FrameworkElement root)
            return root.FindName(saved.Button) as Button;
        return null;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.Playback.PropertyChanged -= Playback_PropertyChanged;
        App.Favourites.Changed -= Favourites_Changed;
        App.TagEdits.LibraryChanged -= Library_Changed;
    }

    private void Library_Changed(object? sender, EventArgs e)
    {
        // Kedua panel bisa digulir sendiri-sendiri. Simpan album yang terlihat, karena
        // penyisipan album baru di atas mengubah offset semua album sesudahnya.
        string artist = _shownArtist;
        var button = IsLoaded ? FocusManager.GetFocusedElement(XamlRoot) as Button : null;
        var saved = DetailPosition(button?.Name, button?.Tag);
        double? buttonTop = null;
        if (button is not null && DetailButton(saved) == button)
        {
            double y = ContentTop(button) - saved.Offset;
            if (y < DetailScroller.ViewportHeight && y + button.ActualHeight > 0)
                buttonTop = y;
        }
        var anchor = VisibleAlbum();
        LibraryVisit.Refresh(ArtistList, () => LoadArtistList(artist, restoring: true));
        _libraryVersion = App.TagEdits.Version;
        if (!IsLoaded || ArtistList.SelectedItem is null ||
            !string.Equals(artist, _shownArtist, StringComparison.OrdinalIgnoreCase)) return;

        double offset = saved.Offset;
        if (buttonTop is double top && DetailButton(saved) is { } focused)
            offset = ContentTop(focused) - top;
        else if (anchor is { } album)
        {
            int index = _blocks.FindIndex(b => b.Summary.Title == album.Title && b.Summary.Artist == album.Artist);
            if (index >= 0)
            {
                var block = AlbumRepeater.GetOrCreateElement(index);
                DetailScroller.UpdateLayout();
                offset = ContentTop(block) - album.Top;
            }
        }
        DetailScroller.ChangeView(null, Math.Clamp(offset, 0, DetailScroller.ScrollableHeight), null, true);
        DetailScroller.UpdateLayout();
        if (buttonTop is not null)
            DetailButton(saved)?.Focus(FocusState.Programmatic);
    }

    private double ContentTop(UIElement block) =>
        block.TransformToVisual((UIElement)DetailScroller.Content).TransformPoint(new Point()).Y;

    private (string Artist, string Title, double Top)? VisibleAlbum()
    {
        double offset = DetailScroller.VerticalOffset;
        if (offset <= 0) return null;
        for (int i = 0; i < _blocks.Count; i++)
        {
            if (AlbumRepeater.TryGetElement(i) is not FrameworkElement element) continue;
            double top = ContentTop(element) - offset;
            if (top + element.ActualHeight > 0 && top < DetailScroller.ViewportHeight)
                return (_blocks[i].Summary.Artist, _blocks[i].Summary.Title, top);
        }
        return null;
    }

    // Favorit diubah dari tempat lain (LCD, menu, halaman lain): bintang di baris ikut berubah
    private void Favourites_Changed(object? sender, EventArgs e)
    {
        if (Header.ViewMenu.Options.OnlyFavourites) Library_Changed(sender, e);
        else TrackRow.RefreshFavourites(_blocks.SelectMany(b => b.Rows));
    }

    private void ArtistList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is ArtistItem artist)
            artist.EnsureCover();
    }

    private void ArtistList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ArtistList.SelectedItem is ArtistItem artist)
        {
            AppSettings.Set(SelectedArtistSetting, artist.Summary.Name);
            ShowArtist(artist);
        }
    }

    // Artis yang sedang tampil di kanan, untuk tombol nama artis
    private string _shownArtist = "";
    private int _libraryVersion;

    private void ArtistName_Click(object sender, RoutedEventArgs e)
    {
        _invoked = DetailPosition(nameof(ArtistNameButton), null);
        Frame.Navigate(typeof(ArtistPage), _shownArtist, Animations.DrillIn);
    }

    private void ShowArtist(ArtistItem artist)
    {
        var albums = App.Database.GetArtistAlbums(artist.Summary.Name);
        _blocks = albums
            .Select(album => new AlbumBlock(album, App.Database.GetAlbumTracks(album.Artist, album.Title)))
            .ToList();

        ArtistNameText.Text = artist.Name;
        _shownArtist = artist.Summary.Name; // nama kunci (kosong untuk Unknown Artist), sama dengan halaman artis
        ArtistCountText.Text =
            $"{Formatters.Count(_blocks.Count, "album")}, {Formatters.Count(_blocks.Sum(b => b.Tracks.Count), "song")}";
        AlbumRepeater.ItemsSource = _blocks;

        // Satu artis biasanya hanya punya beberapa album, jadi semua cover-nya langsung dimuat
        foreach (var block in _blocks)
            block.EnsureCover();

        MarkNowPlaying();
        DetailScroller.ChangeView(null, 0, null, true); // kembali ke atas
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        var tracks = _blocks.SelectMany(b => b.Tracks).ToList();
        if (tracks.Count > 0)
            App.Playback.PlayQueue(tracks, 0);
    }

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        App.Playback.PlayShuffled(_blocks.SelectMany(b => b.Tracks).ToList());
    }

    private void AlbumRepeater_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Klik dua kali sebuah lagu: putar lagu itu, dengan isi albumnya sebagai antrean
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not TrackRow row)
            return;

        var block = _blocks.FirstOrDefault(b => b.Rows.Contains(row));
        if (block is not null)
            App.Playback.PlayQueue(block.Tracks, block.Rows.IndexOf(row));
    }

    private void AlbumRepeater_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not TrackRow row)
            return;

        var block = _blocks.FirstOrDefault(b => b.Rows.Contains(row));
        if (block is not null)
            RememberMenu("RowMoreButton", row, TrackMenu.Show(AlbumRepeater, e.GetPosition(AlbumRepeater),
                block.Tracks, block.Rows.IndexOf(row), goToArtist: false));
    }

    /// <summary>Menu artis: semua lagu artis ini (Play Next, Add to Queue, playlist, info, dan halaman artisnya).</summary>
    private void ArtistMore_Click(object sender, RoutedEventArgs e)
    {
        var tracks = _blocks.SelectMany(b => b.Tracks).ToList();
        if (tracks.Count > 0 && sender is FrameworkElement button)
            RememberMenu(nameof(ArtistMoreButton), null,
                TrackMenu.ShowForArtist(button, new Point(0, button.ActualHeight), tracks, _shownArtist));
    }

    // Bukan halaman album: Get Album Info kembali ke sini setelah disimpan. Halaman ini memuat ulang albumnya sendiri
    // saat kembali (lihat OnNavigatedTo).
    private void AlbumMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AlbumBlock block } button)
            RememberMenu(button.Name, block,
                TrackMenu.ShowForAlbum(button, new Point(0, button.ActualHeight), block.Tracks, fromAlbumPage: false));
    }

    private void RowMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TrackRow row } button)
            return;
        var block = _blocks.FirstOrDefault(b => b.Rows.Contains(row));
        if (block is not null)
            RememberMenu(button.Name, row, TrackMenu.Show(button, new Point(0, button.ActualHeight),
                block.Tracks, block.Rows.IndexOf(row), goToArtist: false));
    }

    // Cover album membesar sedikit saat kursor di atasnya
    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, true);

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, false);

    private void AlbumCover_Tapped(object sender, TappedRoutedEventArgs e) => OpenAlbum(sender);

    private void AlbumTitle_Click(object sender, RoutedEventArgs e) => OpenAlbum(sender);

    /// <summary>Cover dan judul album sama-sama membuka halaman albumnya; itemnya dibawa lewat Tag.</summary>
    private void OpenAlbum(object sender)
    {
        if ((sender as FrameworkElement)?.Tag is AlbumBlock block)
        {
            _invoked = DetailPosition("AlbumTitleButton", block);
            Frame.Navigate(typeof(AlbumDetailPage), block.Summary, Animations.DrillIn);
        }
    }

    private void Playback_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Services.PlaybackService.CurrentTrack))
            MarkNowPlaying();
    }

    private void MarkNowPlaying()
    {
        string? playingPath = App.Playback.CurrentTrack?.FilePath;
        foreach (var row in _blocks.SelectMany(b => b.Rows))
            row.IsPlaying = row.Track.FilePath == playingPath;
    }
}
