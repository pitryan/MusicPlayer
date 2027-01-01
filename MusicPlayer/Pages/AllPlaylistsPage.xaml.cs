using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Helpers;
using MusicPlayer.ViewModels;

namespace MusicPlayer.Pages;

public sealed partial class AllPlaylistsPage : Page
{
    private LibraryVisit _visit = new();

    public AllPlaylistsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _visit = LibraryVisit.From(e.Parameter);
        Load();
        App.Playlists.Changed += Library_Changed;
        App.Favourites.Changed += Library_Changed;
        App.TagEdits.LibraryChanged += Library_Changed; // isi smart playlist ikut berubah
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        if (!e.Cancel && IsLoaded)
            _visit.Capture(PlaylistGrid);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.Playlists.Changed -= Library_Changed;
        App.Favourites.Changed -= Library_Changed;
        App.TagEdits.LibraryChanged -= Library_Changed;
    }

    private void Library_Changed(object? sender, EventArgs e) => LibraryVisit.Refresh(PlaylistGrid, Load);

    private void Load()
    {
        var playlists = App.Playlists.GetAll();
        var items = new List<PlaylistItem> { PlaylistItem.Favourites(App.Database.GetFavouriteTracks().Count) };
        items.AddRange(playlists.Select(p => new PlaylistItem(p)));
        PlaylistGrid.ItemsSource = items;
        Header.Detail = Formatters.Count(playlists.Count, "playlist");
    }

    private void PlaylistGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is PlaylistItem item)
            item.EnsureCovers();
    }

    private void PlaylistGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PlaylistItem item)
        {
            _visit.Invoked(item);
            var visit = new LibraryVisit(item.Summary is { } summary ? summary.Id : PlaylistPage.Favourites);
            Frame.Navigate(typeof(PlaylistPage), visit, Animations.DrillIn);
        }
    }

    private async void NewPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.AskNameAsync("New Playlist", "Create") is { } name)
            App.MainWindow.ShowPlaylist(App.Playlists.Create(name));
    }

    private async void NewSmartPlaylist_Click(object sender, RoutedEventArgs e) => await SmartPlaylistDialog.CreateAsync();

    private async void ImportPlaylist_Click(object sender, RoutedEventArgs e) => await PlaylistFiles.ImportAsync();

    // Kotak membesar sedikit saat kursor di atasnya, seperti Apple Music
    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, true);

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, false);

    // Ukuran kotak mengikuti lebar grid (Apple Music: sekitar 240 px, 6 per baris di jendela 1920 px)
    private void PlaylistGrid_SizeChanged(object sender, SizeChangedEventArgs e) => TileGrid.Fit(PlaylistGrid);

    private void PlaylistGrid_Loaded(object sender, RoutedEventArgs e)
    {
        TileGrid.Fit(PlaylistGrid);
        _visit.Restore(PlaylistGrid);
    }
}
