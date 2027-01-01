using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;
using MusicPlayer.ViewModels;
using MusicPlayer.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace MusicPlayer.Pages;

/// <summary>
/// Halaman playlist. Parameter navigasinya <see cref="Favourites"/> untuk Favourite Songs, atau id playlist
/// (long) untuk playlist buatan sendiri.
/// </summary>
public sealed partial class PlaylistPage : Page
{
    /// <summary>Parameter navigasi untuk Favourite Songs.</summary>
    public const string Favourites = "favourites";

    private const int CoverPixelWidth = 2 * CollectionHeaderPanel.MaxCover;

    private LibraryVisit _visit = new();
    private long? _playlistId;               // null = Favourite Songs
    private string _name = "";
    private ObservableCollection<TrackRow> _rows = [];
    private List<TrackRow> _allRows = [];
    private int _coverVersion;

    // Perubahan dari halaman ini sendiri (seret, hapus baris) sudah diterapkan langsung ke daftar; memuat ulang hanya
    // akan menggulir daftar kembali ke atas
    private bool _ignoreChanges;

    public PlaylistPage()
    {
        InitializeComponent();
        Loaded += (_, _) => _visit.Restore(TrackList, FeaturedArtistsList, FeaturedScroller);
        Animations.AttachVisibilityFade(FeaturedArtistsSection);
        ViewMenu.Changed += (_, _) => ApplyView();
    }

    private bool IsFavourites => _playlistId is null;

    // Smart playlist: isinya mengikuti aturan, jadi tidak bisa diurutkan, ditambah, atau dikurangi sendiri
    private bool _isSmart;

    private List<Track> Tracks => _rows.Select(r => r.Track).ToList();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _visit = LibraryVisit.From(e.Parameter);
        _playlistId = _visit.Parameter is long id ? id : null;
        _isSmart = _playlistId is long playlist && App.Playlists.GetRules(playlist) is not null;

        ViewMenu.Configure(IsFavourites ? "Favourites" : $"Playlist.{_playlistId}",
            LibraryViewMenu.TrackSorts(IsFavourites ? "Date Favourited" : _isSmart ? "Smart Playlist Order" : "Playlist Order"),
            showFilter: !IsFavourites);
        ViewMenu.Restore(_visit.Options);
        Load();

        App.Playback.PropertyChanged += Playback_PropertyChanged;
        App.Favourites.Changed += Favourites_Changed;
        App.Playlists.Changed += Playlists_Changed;
        App.TagEdits.LibraryChanged += Library_Changed;
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        base.OnNavigatingFrom(e);
        if (!e.Cancel && IsLoaded)
            _visit.Capture(TrackList, ViewMenu, FeaturedArtistsList, FeaturedScroller);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.Playback.PropertyChanged -= Playback_PropertyChanged;
        App.Favourites.Changed -= Favourites_Changed;
        App.Playlists.Changed -= Playlists_Changed;
        App.TagEdits.LibraryChanged -= Library_Changed;
    }

    // Lagu di library berubah (scan, edit tag): isi smart playlist dihitung ulang. Riwayat putar sengaja tidak memuat
    // ulang selagi halaman ini terbuka, supaya daftar "Most Played" tidak berpindah-pindah saat lagunya sedang diputar.
    private void Library_Changed(object? sender, EventArgs e)
    {
        if (_isSmart)
            Load();
    }

    private void Load()
    {
        IEnumerable<TrackRow> rows;
        if (_playlistId is long id)
        {
            _name = App.Playlists.Find(id)?.Name ?? "";
            rows = App.Playlists.GetEntries(id)
                .Select((entry, index) => new TrackRow(entry.Track, index) { PlaylistItemId = entry.ItemId });
        }
        else
        {
            _name = "Favourite Songs";
            rows = App.Database.GetFavouriteTracks().Select((track, index) => new TrackRow(track, index));
        }

        _allRows = rows.ToList();
        TitleText.Text = _name;
        ApplyView();
        _ = LoadCoverAsync();
        var artists = LibraryBrowse.FeaturedArtists(_allRows.Select(r => r.Track)).Select(a => new ArtistItem(a)).ToList();
        FeaturedArtistsList.ItemsSource = artists;
        FeaturedArtistsSection.Visibility = artists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyView()
    {
        _rows = new ObservableCollection<TrackRow>(LibraryBrowse.Tracks(_allRows, r => r.Track,
            ViewMenu.Options, App.Favourites.IsFavourite));
        TrackRow.RefreshFavourites(_rows);
        Restripe();
        TrackList.ItemsSource = _rows;
        bool reorderable = !IsFavourites && !_isSmart && ViewMenu.Options.Sort == BrowseSort.Default
            && !ViewMenu.Options.OnlyFavourites;
        TrackList.CanDragItems = TrackList.CanReorderItems = TrackList.AllowDrop = reorderable;
        UpdateHeader();
        MarkNowPlaying();
    }

    /// <summary>Jumlah lagu, durasi, cover, dan pesan kosong; dipanggil setiap kali isi daftar berubah.</summary>
    private void UpdateHeader()
    {
        var total = TimeSpan.FromTicks(_rows.Sum(r => r.Track.Duration.Ticks));
        bool empty = _rows.Count == 0;
        string kind = _isSmart ? "Smart Playlist · " : "";
        MetaText.Text = empty ? kind.TrimEnd(' ', '·') : $"{kind}{Formatters.Count(_rows.Count, "song")} · {Formatters.LongDuration(total)}";
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ColumnHeaders.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        PlayButton.IsEnabled = !empty;
        ShuffleButton.IsEnabled = !empty;
        EmptyTitle.Text = IsFavourites ? "No favourite songs yet" : _isSmart ? "No songs match the rules" : "This playlist is empty";
        EmptyDetail.Text = IsFavourites
            ? "Click the star in the player at the top, or choose Favourite from a song's menu."
            : _isSmart
                ? "Songs appear here as soon as they match. To change the rules, choose Edit Smart Playlist from the ··· menu."
                : "Add songs with Add to Playlist in a song's or an album's menu.";
        if (empty && ViewMenu.Options.OnlyFavourites && _allRows.Count > 0)
        {
            EmptyTitle.Text = "No favourite songs in this playlist";
            EmptyDetail.Text = "Choose All Items to see the whole playlist.";
        }
    }

    private async Task LoadCoverAsync()
    {
        int version = ++_coverVersion;
        CoverCache.Unbind(this);
        FavouritesTile.Visibility = IsFavourites ? Visibility.Visible : Visibility.Collapsed;

        // Cover dari album yang berbeda, dalam urutan playlist: 4 atau lebih jadi mozaik, kurang dari itu satu cover
        var paths = new List<string>();
        var albums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in _allRows.Select(r => r.Track))
        {
            if (paths.Count == 4)
                break;
            if (albums.Add($"{track.AlbumArtist ?? track.Artist}|{track.Album}"))
                paths.Add(track.FilePath);
        }

        bool mosaic = !IsFavourites && paths.Count >= 4;
        bool single = !IsFavourites && paths.Count is >= 1 and < 4;
        MosaicCover.Visibility = mosaic ? Visibility.Visible : Visibility.Collapsed;
        SingleCover.Visibility = single ? Visibility.Visible : Visibility.Collapsed;

        var brushes = new[] { Mosaic1, Mosaic2, Mosaic3, Mosaic4 };
        if (!single)
            SingleCoverBrush.ImageSource = null;
        if (!mosaic)
            foreach (var brush in brushes)
                brush.ImageSource = null;
        if (single)
        {
            await CoverCache.BindAsync(this, paths[0], CoverPixelWidth, image => SingleCoverBrush.ImageSource = image);
        }
        else if (mosaic)
        {
            for (int i = 0; i < 4; i++)
            {
                var brush = brushes[i];
                await CoverCache.BindAsync(this, paths[i], CoverPixelWidth / 2, image => brush.ImageSource = image, slot: i);
                if (version != _coverVersion)
                    return; // isi playlist sudah berubah lagi; cover yang lebih baru sedang dimuat
            }
        }
    }

    private void Favourites_Changed(object? sender, EventArgs e)
    {
        // Favourite Songs: daftar dimuat ulang, jadi lagu yang baru difavoritkan langsung muncul paling atas.
        // Playlist lain: cukup bintang di barisnya.
        if (IsFavourites)
            Load();
        else if (ViewMenu.Options.OnlyFavourites)
            ApplyView();
        else
            TrackRow.RefreshFavourites(_rows);
    }

    private void Playlists_Changed(object? sender, EventArgs e)
    {
        if (!IsFavourites && !_ignoreChanges)
            Load();
    }

    private void Playback_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackService.CurrentTrack))
            MarkNowPlaying();
    }

    private void MarkNowPlaying()
    {
        string? playingPath = App.Playback.CurrentTrack?.FilePath;
        foreach (var row in _rows)
            row.IsPlaying = row.Track.FilePath == playingPath;
    }

    private void Restripe()
    {
        for (int i = 0; i < _rows.Count; i++)
            _rows[i].SetIndex(i);
    }

    private void TrackList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (_playlistId is not long id || args.DropResult != DataPackageOperation.Move || !TrackList.CanReorderItems)
            return;

        var order = _rows.Select(r => r.PlaylistItemId!.Value).ToList();
        _ignoreChanges = true;
        try
        {
            App.Playlists.Reorder(id, order);
            _allRows = _rows.ToList();
            Restripe();
            UpdateHeader(); // urutan album berubah, jadi cover mozaik bisa ikut berubah
            _ = LoadCoverAsync();
        }
        catch (ArgumentException)
        {
            Load(); // isi playlist sempat berubah di tempat lain: tampilkan isinya yang sekarang
        }
        finally
        {
            _ignoreChanges = false;
        }
    }

    /// <summary>"Remove from Playlist" di menu baris: hanya baris itu, walaupun lagu yang sama ada dua kali.</summary>
    private void RemoveRow(TrackRow row)
    {
        if (_playlistId is not long id || row.PlaylistItemId is not long itemId)
            return;

        _ignoreChanges = true;
        try
        {
            App.Playlists.Remove(id, new[] { itemId });
        }
        finally
        {
            _ignoreChanges = false;
        }

        Load();
    }

    private void FeaturedArtists_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ArtistItem artist)
        {
            _visit.Invoked(artist);
            Frame.Navigate(typeof(ArtistPage), artist.Summary.Name, Animations.DrillIn);
        }
    }

    private void FeaturedArtists_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is ArtistItem artist) artist.EnsureCover();
    }

    internal MenuFlyout? ShowRowMenu(UIElement target, Point position, TrackRow row)
    {
        int index = _rows.IndexOf(row);
        var menu = TrackMenu.Show(target, position, Tracks, index,
            removeFromPlaylist: IsFavourites || _isSmart ? null : () => RemoveRow(row));
        _visit.MenuOpened(row, menu);
        return menu;
    }

    private void PlaylistMore_Click(object sender, RoutedEventArgs e)
    {
        var tracks = Tracks;
        var menu = new MenuFlyout();

        TrackMenu.AddQueueItems(menu, tracks);

        // File M3U8 untuk aplikasi lain; smart playlist diekspor dengan isinya saat ini
        var export = TrackMenu.CreateItem("Export Playlist…", "", () => _ = PlaylistFiles.ExportAsync(_name, tracks));
        export.IsEnabled = tracks.Count > 0;
        menu.Items.Add(export);

        // Lagu-lagunya disalin ke pemutar portabel atau kartu SD, bersama playlist .m3u-nya
        var send = TrackMenu.CreateItem("Send to Device…", "", () => _ = DeviceSender.SendAsync(_name, tracks));
        send.IsEnabled = tracks.Count > 0;
        menu.Items.Add(send);

        if (_playlistId is long id)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            if (_isSmart)
                menu.Items.Add(TrackMenu.CreateItem("Edit Smart Playlist…", MainWindow.SmartPlaylistGlyph, () => _ = SmartPlaylistDialog.EditAsync(id, _name)));
            else
                menu.Items.Add(TrackMenu.CreateItem("Rename…", "\uE8AC", () => _ = RenameAsync(id)));
            menu.Items.Add(TrackMenu.CreateItem("Delete Playlist…", "\uE74D", () => _ = DeleteAsync(id)));
        }
        menu.ShowAt(PlaylistMoreButton, new Point(0, PlaylistMoreButton.ActualHeight));
    }

    private async Task RenameAsync(long id)
    {
        if (await Dialogs.AskNameAsync("Rename Playlist", "Rename", _name) is { } name)
            App.Playlists.Rename(id, name);
    }

    private async Task DeleteAsync(long id)
    {
        bool confirmed = await Dialogs.ConfirmAsync(
            $"Delete \"{_name}\"?", "The playlist will be deleted. Its songs stay in your library.", "Delete");
        if (!confirmed)
            return;

        _ignoreChanges = true;
        App.Playlists.Delete(id);
        App.MainWindow.ShowSection(MainWindow.AllPlaylistsTag);
    }

    private void TrackList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        // Cover kecil baru dimuat saat barisnya akan tampil, supaya daftar panjang tetap ringan
        if (!args.InRecycleQueue && args.Item is TrackRow row)
            row.EnsureCover();
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count > 0)
            App.Playback.PlayQueue(Tracks, 0);
    }

    private void Shuffle_Click(object sender, RoutedEventArgs e) => App.Playback.PlayShuffled(Tracks);

    private void RowMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrackRow row } button)
            ShowRowMenu(button, new Point(0, button.ActualHeight), row);
    }

    private void TrackList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TrackRow row)
            ShowRowMenu(TrackList, e.GetPosition(TrackList), row);
    }

    private void TrackList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Klik dua kali: putar lagu itu, dengan seluruh playlist ini sebagai antrean
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TrackRow row)
        {
            int index = _rows.IndexOf(row);
            if (index >= 0)
                App.Playback.PlayQueue(Tracks, index);
        }
    }
}
