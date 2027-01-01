using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;
using MusicPlayer.ViewModels;
using Windows.Foundation;

namespace MusicPlayer.Pages;

/// <summary>Hasil pencarian dari sidebar. Sesi mengikuti entri Frame, bukan umur halaman.</summary>
public sealed partial class SearchPage : Page
{
    private SearchSession _session = null!;
    private object? _invokedResult;
    private List<Track> _songs = [];

    public SearchPage()
    {
        InitializeComponent();
        Animations.AttachVisibilityFade(ArtistsSection, AlbumsSection, SongsSection);
        ((UIElement)ResultsScroller.Content).BringIntoViewRequested += Results_BringIntoViewRequested;
        Loaded += ResultsLoaded;
    }

    private void Results_BringIntoViewRequested(UIElement sender, BringIntoViewRequestedEventArgs args)
    {
        // ListView bisa meneruskan permintaan gulir dari baris lama setelah fokus
        // kembali ke kotak pencarian. Jangan geser kueri baru ke baris yang sudah hilang.
        if (args.TargetElement is not ScrollViewer) return;
        for (var node = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; node is not null;
             node = VisualTreeHelper.GetParent(node))
            if (node == sender) return;
        args.Handled = true;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _session = (SearchSession)e.Parameter;
        ShowResults();
        App.TagEdits.LibraryChanged += Library_Changed;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.TagEdits.LibraryChanged -= Library_Changed;
    }

    // Kotak pencarian bisa berisi ketikan baru yang masih menunggu timer. Segarkan kueri yang tampil saja.
    private void Library_Changed(object? sender, EventArgs e) => UpdateQuery(_session.Query);

    internal bool UpdateQuery(string query)
    {
        bool changed = _session.ChangeQuery(query);
        if (!changed && _session.LibraryVersion == App.TagEdits.Version)
            return false;

        var position = !changed && IsLoaded ? CapturePosition() : null;
        bool restoreFocus = position?.Target is not null && _invokedResult is null;
        if (position is { Target: null, Offset: > 0 })
            position = AnchorVisibleResult(position);
        if (changed)
            _invokedResult = null;
        SongResults.SelectedItem = null;
        ShowResults();
        if (position is null)
            ResultsScroller.ChangeView(null, 0, null, true);
        else
        {
            ResultsScroller.UpdateLayout();
            RestorePosition(position, restoreFocus);
        }
        return changed;
    }

    private void ShowResults()
    {
        var query = _session.Query;
        HeaderText.Text = query.Length == 0 ? "Search" : $"Results for \u201C{query}\u201D";
        NoResultsText.Text = query.Length == 0 ? "Type a title, artist, or album to search."
            : "No results. Try another title, artist, or album.";
        var results = _session.Results(App.Database, App.TagEdits.Version);
        var artists = results.Artists.Select(a => new ArtistItem(a)).ToList();
        var albums = results.Albums.Select(a => new AlbumItem(a)).ToList();
        _songs = results.Songs.ToList();

        ArtistResults.ItemsSource = artists;
        AlbumResults.ItemsSource = albums;
        SongResults.ItemsSource = _songs;

        // Hasilnya sedikit, jadi semua foto dan cover langsung dimuat
        foreach (var artist in artists)
            artist.EnsureCover();
        foreach (var album in albums)
            album.EnsureCover();

        ArtistsSection.Visibility = artists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AlbumsSection.Visibility = albums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SongsSection.Visibility = _songs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoResultsText.Visibility = artists.Count + albums.Count + _songs.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        if (!e.Cancel && IsLoaded)
            _session.Position = CapturePosition();
    }

    private static SearchTarget? TargetFor(object? result) => result switch
    {
        ArtistItem artist => new SearchTarget.Artist(artist.Summary.Name),
        AlbumItem album => new SearchTarget.Album(album.Summary.Artist, album.Summary.Title),
        Track track => new SearchTarget.Song(track.FilePath),
        _ => null
    };

    // Saat fokus ada di luar hasil, ikuti baris teratas yang terlihat tanpa memindahkan fokus ke sana.
    private SearchPosition AnchorVisibleResult(SearchPosition position)
    {
        foreach (ListViewBase list in new ListViewBase[] { ArtistResults, AlbumResults, SongResults })
        {
            for (int i = 0; i < list.Items.Count; i++)
            {
                if (list.ContainerFromIndex(i) is not SelectorItem { ActualHeight: > 0 } item) continue;
                double top = ContentTop(item) - position.Offset;
                if (top < ResultsScroller.ViewportHeight && top + item.ActualHeight > 0)
                    return position with { Target = TargetFor(list.Items[i]), TargetTop = top };
            }
        }
        return position;
    }

    private SearchPosition CapturePosition()
    {
        // Klik dan menu lagu menentukan tujuan sendiri. Forward bisa tiba sebelum event GotFocus.
        var focused = FocusManager.GetFocusedElement(XamlRoot) as SelectorItem;
        var target = TargetFor(_invokedResult ?? focused?.Content);
        double top = 0;
        if (Container(target) is { ActualHeight: > 0 } item)
        {
            top = ContentTop(item) - ResultsScroller.VerticalOffset;
            // Pengguna mungkin sudah menggulir jauh dari hasil yang terakhir difokus.
            if (top >= ResultsScroller.ViewportHeight || top + item.ActualHeight <= 0)
                target = null;
        }
        else
            target = null;
        return new(ResultsScroller.VerticalOffset, (SongResults.SelectedItem as Track)?.FilePath, target, top);
    }

    private Control? Container(SearchTarget? target) => target switch
    {
        SearchTarget.Artist artist => FindContainer<ArtistItem>(ArtistResults, a => a.Summary.Name == artist.Name),
        SearchTarget.Album album => FindContainer<AlbumItem>(AlbumResults,
            a => a.Summary.Title == album.Title && a.Summary.Artist == album.ArtistName),
        SearchTarget.Song song => FindContainer<Track>(SongResults, t => SameSong(t, song.Path)),
        _ => null
    };

    private static Control? FindContainer<T>(ListViewBase list, Func<T, bool> matches) where T : class
    {
        var result = list.Items.OfType<T>().FirstOrDefault(matches);
        return result is null ? null : list.ContainerFromItem(result) as Control;
    }

    private static bool SameSong(Track song, string path) =>
        string.Equals(song.FilePath, path, StringComparison.OrdinalIgnoreCase);

    // Saat Back langsung disusul Forward, posisi visual scroller bisa tertinggal satu frame dari VerticalOffset.
    private double ContentTop(UIElement item) =>
        item.TransformToVisual((UIElement)ResultsScroller.Content).TransformPoint(new Point()).Y;

    private void ResultsLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= ResultsLoaded;
        if (_session.Position is { } saved && ReferenceEquals(Frame?.Content, this))
            RestorePosition(saved, restoreFocus: true);
    }

    private void RestorePosition(SearchPosition saved, bool restoreFocus)
    {
        if (saved.SelectedSong is { } path)
            SongResults.SelectedItem = _songs.FirstOrDefault(t => SameSong(t, path));
        var item = Container(saved.Target);
        double offset = saved.Offset;
        if (item is not null)
        {
            // Pertahankan juga sampul yang terlihat sebagian. Geser hanya jika jendela baru membuatnya hilang.
            double top = saved.TargetTop;
            if (top >= ResultsScroller.ViewportHeight || top + item.ActualHeight <= 0)
                top = Math.Clamp(top, 0, Math.Max(0, ResultsScroller.ViewportHeight - item.ActualHeight));
            offset = ContentTop(item) - top;
        }
        ResultsScroller.ChangeView(null, Math.Clamp(offset, 0, ResultsScroller.ScrollableHeight), null, true);
        if (restoreFocus && (item is null || !item.Focus(FocusState.Programmatic)))
            App.MainWindow.FocusSearch();
    }

    private void ArtistResults_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ArtistItem artist)
        {
            _invokedResult = artist;
            Frame.Navigate(typeof(ArtistPage), artist.Summary.Name, Animations.DrillIn);
        }
    }

    private void AlbumResults_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AlbumItem album)
        {
            _invokedResult = album;
            Frame.Navigate(typeof(AlbumDetailPage), album.Summary, AlbumCoverAnimation.Open(AlbumResults, album));
        }
    }

    // Kotak membesar sedikit saat kursor di atasnya, seperti Apple Music
    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, true);

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, false);

    private void SongResults_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Track track)
            ShowSongMenu(track, e.GetPosition(SongResults));
    }

    internal MenuFlyout? ShowSongMenu(Track track, Point position)
    {
        int index = _songs.IndexOf(track);
        if (index < 0)
            return null;

        // Fokus berpindah ke flyout. Setelah menu ditutup, Forward mengikuti fokus yang baru.
        var menu = TrackMenu.CreateForTrack(_songs, index);
        _invokedResult = track;
        menu.Closed += (_, _) => _invokedResult = null;
        menu.ShowAt(SongResults, position);
        return menu;
    }

    private void SongResults_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Klik dua kali: putar lagu itu, dengan semua lagu hasil pencarian sebagai antrean
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Track track)
        {
            int index = _songs.IndexOf(track);
            if (index >= 0)
                App.Playback.PlayQueue(_songs, index);
        }
    }
}
