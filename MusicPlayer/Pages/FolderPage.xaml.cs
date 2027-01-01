using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.ViewModels;
using MusicPlayer.Controls;
using Windows.Foundation;

namespace MusicPlayer.Pages;

/// <summary>
/// Isi sebuah folder: subfolder-subfolder dan lagu yang ada langsung di folder itu.
/// Parameter navigasinya adalah path folder.
/// </summary>
public sealed partial class FolderPage : Page
{
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    private string _folder = "";
    private LibraryVisit _visit = new();
    private List<Track> _tracks = [];
    private List<TrackRow> _rows = [];

    public FolderPage()
    {
        InitializeComponent();
        Loaded += (_, _) => _visit.Restore(TrackList, SubfolderGrid);
        ViewMenu.Configure("Folders", LibraryViewMenu.TrackSorts("Folder Order"));
        ViewMenu.Changed += (_, _) => ApplyView();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _visit = LibraryVisit.From(e.Parameter);
        if (_visit.Parameter is not string folder)
            return;

        ViewMenu.Restore(_visit.Options);
        _folder = LibraryPaths.WithoutTrailingSeparator(folder);
        FolderNameText.Text = LibraryPaths.DisplayName(_folder);
        PathBar.ItemsSource = BuildCrumbs(_folder);
        ApplyView();

        App.Playback.PropertyChanged += Playback_PropertyChanged;
        App.TagEdits.LibraryChanged += Library_Changed;
        App.Favourites.Changed += Favourites_Changed;
    }

    private void Library_Changed(object? sender, EventArgs e) =>
        LibraryVisit.Refresh(TrackList, ApplyView, SubfolderGrid);

    private void ApplyView()
    {
        // Favourites menyimpan path yang hilang agar bintangnya kembali saat file ditemukan lagi.
        // Hitungan dan subfolder di sini hanya mengikuti lagu yang ada sekarang.
        var favourites = ViewMenu.Options.OnlyFavourites ? App.Database.GetFavouritePaths(availableOnly: true) : null;
        var subfolders = App.Database.GetSubfolders(_folder)
            .Where(f => favourites is null || favourites.Any(p => LibraryPaths.IsUnder(p, f.Path)))
            .Select(f => new FolderItem(f)).ToList();
        SubfolderGrid.ItemsSource = subfolders;
        SubfolderGrid.Visibility = subfolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var subfolder in subfolders)
            subfolder.EnsureCover();

        _tracks = LibraryBrowse.Tracks(App.Database.GetFolderTracks(_folder, includeSubfolders: false),
            t => t, ViewMenu.Options, App.Favourites.IsFavourite).ToList();
        _rows = _tracks.Select((track, index) => new TrackRow(track, index)).ToList();
        TrackList.ItemsSource = _rows;
        SongsHeader.Visibility = _tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        int totalSongs = favourites is not null ? favourites.Count(p => LibraryPaths.IsUnder(p, _folder))
            : App.Database.CountTracks(_folder);
        FolderCountText.Text =
            $"{Formatters.Count(subfolders.Count, "folder")}, {Formatters.Count(totalSongs, "song")}";

        FilterEmptyText.Visibility = ViewMenu.Options.OnlyFavourites && totalSongs == 0 ? Visibility.Visible : Visibility.Collapsed;
        MarkNowPlaying();
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        if (!e.Cancel && IsLoaded)
            _visit.Capture(TrackList, ViewMenu, SubfolderGrid);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.TagEdits.LibraryChanged -= Library_Changed;
        App.Playback.PropertyChanged -= Playback_PropertyChanged;
        App.Favourites.Changed -= Favourites_Changed;
    }

    // Favorit diubah dari tempat lain (LCD, menu, halaman lain): bintang di baris ikut berubah
    private void Favourites_Changed(object? sender, EventArgs e)
    {
        if (ViewMenu.Options.OnlyFavourites) Library_Changed(sender, e);
        else TrackRow.RefreshFavourites(_rows);
    }

    /// <summary>Jalur dari folder library sampai folder ini, misalnya "music" › "Japan" › "YOASOBI".</summary>
    private static List<FolderCrumb> BuildCrumbs(string folder)
    {
        string? libraryFolder = App.Database.GetFolders().FirstOrDefault(f => LibraryPaths.IsUnder(folder, f));
        if (libraryFolder is null)
            return [new FolderCrumb(LibraryPaths.DisplayName(folder), folder)];

        string current = LibraryPaths.WithoutTrailingSeparator(libraryFolder);
        var crumbs = new List<FolderCrumb> { new(LibraryPaths.DisplayName(current), current) };

        string relative = folder.Length > current.Length ? folder[current.Length..] : "";
        foreach (string part in relative.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            crumbs.Add(new FolderCrumb(part, current));
        }
        return crumbs;
    }

    private void PathBar_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is FolderCrumb crumb && !string.Equals(crumb.Path, _folder, StringComparison.OrdinalIgnoreCase))
            Frame.Navigate(typeof(FolderPage), new LibraryVisit(crumb.Path));
    }

    private void SubfolderGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FolderItem subfolder)
        {
            _visit.Invoked(subfolder);
            Frame.Navigate(typeof(FolderPage), new LibraryVisit(subfolder.Summary.Path), Animations.DrillIn);
        }
    }

    // Kotak membesar sedikit saat kursor di atasnya, seperti Apple Music
    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, true);

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e) => Animations.Hover((UIElement)sender, false);

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        // Putar semua lagu di folder ini, termasuk yang ada di subfolder, urut path
        var tracks = LibraryBrowse.Tracks(App.Database.GetFolderTracks(_folder, includeSubfolders: true),
            t => t, ViewMenu.Options, App.Favourites.IsFavourite).ToList();
        if (tracks.Count > 0)
            App.Playback.PlayQueue(tracks, 0);
    }

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        App.Playback.PlayShuffled(LibraryBrowse.Tracks(App.Database.GetFolderTracks(_folder, includeSubfolders: true),
            t => t, ViewMenu.Options, App.Favourites.IsFavourite).ToList());
    }

    /// <summary>
    /// Playlist dari folder ini (termasuk subfolder-nya): smart playlist yang selalu mengikuti isi folder, atau playlist biasa
    /// berisi salinan isinya sekarang, yang urutan dan isinya bisa diubah sendiri.
    /// </summary>
    private void FolderMore_Click(object sender, RoutedEventArgs e)
    {
        string name = LibraryPaths.DisplayName(_folder);
        var menu = new MenuFlyout();

        var smart = TrackMenu.CreateItem("New Smart Playlist from Folder…", MainWindow.SmartPlaylistGlyph, () =>
            _ = SmartPlaylistDialog.CreateAsync(name, new SmartPlaylistRules(MatchAll: true, [new SmartRule(SmartField.Folder, SmartOperator.Is, _folder)])));
        ToolTipService.SetToolTip(smart, "Follows this folder: songs added to it later appear automatically.");
        menu.Items.Add(smart);

        var copy = TrackMenu.CreateItem("New Playlist from Folder…", "", () => _ = CopyToPlaylistAsync(name));
        ToolTipService.SetToolTip(copy, "A copy of the songs in this folder now, which you can reorder and edit.");
        menu.Items.Add(copy);

        menu.ShowAt(FolderMoreButton, new Point(0, FolderMoreButton.ActualHeight));
    }

    private async System.Threading.Tasks.Task CopyToPlaylistAsync(string name)
    {
        var tracks = App.Database.GetFolderTracks(_folder, includeSubfolders: true);
        if (await TrackMenu.CreatePlaylistAsync(tracks, name, "New Playlist from Folder") is { } id)
            App.MainWindow.ShowPlaylist(id);
    }

    private void TrackList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TrackRow row)
            _visit.MenuOpened(row, TrackMenu.Show(TrackList, e.GetPosition(TrackList), _tracks, _rows.IndexOf(row)));
    }

    private void TrackList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TrackRow row)
        {
            int index = _rows.IndexOf(row);
            if (index >= 0)
                App.Playback.PlayQueue(_tracks, index);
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
        foreach (var row in _rows)
            row.IsPlaying = row.Track.FilePath == playingPath;
    }
}
