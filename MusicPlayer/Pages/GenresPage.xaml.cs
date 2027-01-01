using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Helpers;
using MusicPlayer.ViewModels;

namespace MusicPlayer.Pages;

/// <summary>Daftar genre. Klik sebuah genre untuk melihat album-albumnya (lewat AlbumsPage).</summary>
public sealed partial class GenresPage : Page
{
    private int _libraryVersion;
    private LibraryVisit _visit = new();

    public GenresPage()
    {
        InitializeComponent();
        Loaded += (_, _) => _visit.Restore(GenreGrid);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.TagEdits.LibraryChanged += Library_Changed;

        var visit = LibraryVisit.From(e.Parameter);
        if (visit != _visit || _libraryVersion != App.TagEdits.Version)
            LoadGenres();
        _visit = visit;
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        if (!e.Cancel && IsLoaded)
            _visit.Capture(GenreGrid);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.TagEdits.LibraryChanged -= Library_Changed;
    }

    private void Library_Changed(object? sender, EventArgs e) => LibraryVisit.Refresh(GenreGrid, LoadGenres);

    private void LoadGenres()
    {
        _libraryVersion = App.TagEdits.Version;
        var genres = App.Database.GetGenres().Select(g => new GenreItem(g)).ToList();
        GenreGrid.ItemsSource = genres;
        Header.Detail = Formatters.Count(genres.Count, "genre");
        EmptyState.Visibility = genres.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GenreGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is GenreItem genre)
            genre.EnsureCover();
    }

    private void GenreGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is GenreItem genre)
        {
            _visit.Invoked(genre);
            Frame.Navigate(typeof(AlbumsPage), new LibraryVisit("genre:" + genre.Summary.Name), Animations.DrillIn);
        }
    }

    // Kotak membesar sedikit saat kursor di atasnya, seperti Apple Music
    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, true);

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, false);
}
