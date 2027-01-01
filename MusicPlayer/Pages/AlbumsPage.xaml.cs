using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Helpers;
using MusicPlayer.ViewModels;
using MusicPlayer.Library;

namespace MusicPlayer.Pages;

/// <summary>
/// Grid album. Parameter navigasi "recent" menampilkan Recently Added, "recentlyplayed" menampilkan Recently Played,
/// "genre:&lt;nama&gt;" menampilkan album dari satu genre, dan selain itu menampilkan semua album.
/// </summary>
public sealed partial class AlbumsPage : Page
{
    private LibraryVisit _visit = new();
    private string? _mode;
    private int _libraryVersion;

    public AlbumsPage()
    {
        InitializeComponent();
        Header.ViewMenu.Changed += (_, _) => LoadAlbums();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.TagEdits.LibraryChanged += Library_Changed;
        App.Favourites.Changed += Favourites_Changed;
        var visit = LibraryVisit.From(e.Parameter);
        // Frame bisa memakai ulang halaman yang sama untuk grid genre, Recent, dan Albums.
        if (visit == _visit && _libraryVersion == App.TagEdits.Version
            && !Header.ViewMenu.Options.OnlyFavourites)
            return;

        _visit = visit;
        string mode = visit.Parameter as string ?? "albums";
        _mode = mode;
        _libraryVersion = App.TagEdits.Version;
        if (mode is "recent" or RecentlyPlayedMode)
            Header.ViewMenu.Visibility = Visibility.Collapsed;
        else
        {
            Header.ViewMenu.Configure(mode, [(BrowseSort.Title, "Album Title"), (BrowseSort.Artist, "Artist"),
                (BrowseSort.ReleaseYear, "Release Year"), (BrowseSort.DateAdded, "Date Added")]);
            Header.ViewMenu.Restore(_visit.Options);
        }
        LoadAlbums();
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        if (!e.Cancel && IsLoaded)
            _visit.Capture(AlbumGrid, Header.ViewMenu);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.TagEdits.LibraryChanged -= Library_Changed;
        App.Favourites.Changed -= Favourites_Changed;
    }

    private void Library_Changed(object? sender, EventArgs e)
    {
        LibraryVisit.Refresh(AlbumGrid, LoadAlbums);
        _libraryVersion = App.TagEdits.Version;
    }

    private void Favourites_Changed(object? sender, EventArgs e)
    {
        if (_mode is not ("recent" or RecentlyPlayedMode) && Header.ViewMenu.Options.OnlyFavourites)
            Library_Changed(sender, e);
    }

    private const string GenrePrefix = "genre:";

    /// <summary>Parameter navigasi untuk Recently Played.</summary>
    public const string RecentlyPlayedMode = "recentlyplayed";

    // Jumlah album di Recently Played; lebih dari ini jarang dicari lagi lewat halaman ini
    private const int RecentlyPlayedLimit = 60;

    private void LoadAlbums()
    {
        EmptyTitle.Text = "No albums yet";
        EmptyDetail.Text = "Add a music folder in Settings.";

        if (_mode == RecentlyPlayedMode)
        {
            LoadRecentlyPlayed();
            return;
        }

        string? genre = _mode is not null && _mode.StartsWith(GenrePrefix, StringComparison.Ordinal)
            ? _mode[GenrePrefix.Length..]
            : null;

        var sourceAlbums = App.Database.GetAlbums(genre);
        var albums = (_mode == "recent" ? sourceAlbums : LibraryBrowse.Albums(sourceAlbums, Header.ViewMenu.Options,
            Header.ViewMenu.Options.OnlyFavourites ? App.Database.GetFavouriteTracks() : []))
            .Select(a => new AlbumItem(a)).ToList();
        if (_mode != "recent" && Header.ViewMenu.Options.OnlyFavourites)
        {
            EmptyTitle.Text = "No albums with favourite songs";
            EmptyDetail.Text = "Choose All Items to see every album.";
        }
        Header.Detail = $"{albums.Count} albums";
        EmptyState.Visibility = albums.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_mode == "recent")
        {
            Header.Title = "Recently Added";
            var source = new CollectionViewSource
            {
                IsSourceGrouped = true,
                Source = AlbumGroup.ByDateAdded(albums, DateTime.UtcNow),
            };
            AlbumGrid.ItemsSource = source.View;
        }
        else
        {
            Header.Title = genre ?? "Albums";
            AlbumGrid.ItemsSource = albums;
        }
    }

    private void LoadRecentlyPlayed()
    {
        Header.Title = "Recently Played";
        var recent = App.Database.GetRecentlyPlayedAlbums(RecentlyPlayedLimit)
            .Select(r => (Item: new AlbumItem(r.Album), r.LastPlayedUtc))
            .ToList();
        Header.Detail = $"{recent.Count} albums";

        EmptyTitle.Text = "Nothing played yet";
        EmptyDetail.Text = "Albums appear here after you've listened to a song from them.";
        EmptyState.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        AlbumGrid.ItemsSource = new CollectionViewSource
        {
            IsSourceGrouped = true,
            Source = AlbumGroup.ByLastPlayed(recent, DateTime.UtcNow),
        }.View;
    }

    private void AlbumGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        // Dipanggil saat sebuah kotak album akan tampil: saat itulah cover-nya dimuat
        if (!args.InRecycleQueue && args.Item is AlbumItem album)
            album.EnsureCover();
    }

    private void AlbumGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AlbumItem album)
        {
            _visit.Invoked(album);
            Frame.Navigate(typeof(AlbumDetailPage), album.Summary, AlbumCoverAnimation.Open(AlbumGrid, album));
        }
    }

    // Kotak membesar sedikit saat kursor di atasnya, seperti Apple Music
    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, true);

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, false);

    // Ukuran kotak mengikuti lebar grid (Apple Music: sekitar 240 px, 6 per baris di jendela 1920 px)
    private void AlbumGrid_SizeChanged(object sender, SizeChangedEventArgs e) => TileGrid.Fit(AlbumGrid);

    private void AlbumGrid_Loaded(object sender, RoutedEventArgs e)
    {
        TileGrid.Fit(AlbumGrid);
        _visit.Restore(AlbumGrid);

        // Kembali dari halaman album (halaman ini di-cache, jadi Loaded terpicu lagi): cover-nya terbang ke kotaknya
        AlbumCoverAnimation.Return(AlbumGrid);
    }
}
