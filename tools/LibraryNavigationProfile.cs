using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Controls;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Pages;
using MusicPlayer.Services;
using MusicPlayer.ViewModels;
using Windows.Foundation;

namespace MusicPlayer;

internal static partial class ScanPlaybackProfile
{
    private static async Task VerifyLibraryNavigationAsync(MainWindow window)
    {
        var db = App.Database;
        var frame = window.FrameForProfile;
        var root = Folder.CreateSubdirectory("Catalog").FullName;
        db.AddFolder(root);
        var tracks = Enumerable.Range(0, 600).Select(i => new Track
        {
            FilePath = Path.Combine(root, $"song{i:D3}.flac"), FolderPath = root,
            Title = $"Song {i:D3}", Artist = $"Artist {i / 6:D3}", Album = $"Record {i / 12:D2}",
            Duration = TimeSpan.FromMinutes(3), Codec = "FLAC"
        }).ToArray();
        db.UpsertTracks(tracks);
        foreach (var name in tracks.Select(t => t.Artist!).Distinct())
            db.SaveArtistInfo(new ArtistInfo(name) { FetchedUtc = DateTime.UtcNow });

        T Part<T>(string name) where T : FrameworkElement => (T)((Page)frame.Content).FindName(name);
        Task Ready<T>() where T : Page => WaitAsync(() => frame.Content is T { IsLoaded: true }, $"{typeof(T).Name} not loaded");
        static double Top(FrameworkElement item, UIElement parent) => item.TransformToVisual(parent).TransformPoint(new Point()).Y;
        static bool Focused(Control item) => ReferenceEquals(FocusManager.GetFocusedElement(item.XamlRoot), item);

        static async Task<Control> FocusAsync(ListViewBase list, int index)
        {
            list.ScrollIntoView(list.Items[index - 3], ScrollIntoViewAlignment.Leading);
            await WaitAsync(() => list.ContainerFromIndex(index) is Control { ActualHeight: > 0 } c
                && Top(c, list) >= 0 && Top(c, list) + c.ActualHeight <= list.ActualHeight, $"Cannot reach item {index}");
            var item = (Control)list.ContainerFromIndex(index);
            Check(item.Focus(FocusState.Keyboard), $"Cannot focus item {index}");
            return item;
        }

        static ScrollViewer AncestorScroll(DependencyObject element)
        {
            while (element is not ScrollViewer)
                element = VisualTreeHelper.GetParent(element);
            return (ScrollViewer)element;
        }

        static void Invoke(FrameworkElement element)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(element);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        }

        async Task OpenAlbumAsync(MenuFlyout menu)
        {
            var go = menu.Items.OfType<MenuFlyoutItem>().Single(i => i.Text == "Go to Album");
            await WaitAsync(() => go.IsLoaded && go.ActualWidth > 0, "Track menu did not open");
            Invoke(go);
            await Ready<AlbumDetailPage>();
        }

        static async Task RestoredAsync(ListViewBase list, int index, double top, string step)
        {
            try
            {
                await WaitAsync(() => list.ContainerFromIndex(index) is Control c && Focused(c)
                    && Math.Abs(Top(c, list) - top) < 2, $"{step} lost focus or scroll");
            }
            catch (InvalidOperationException)
            {
                var focused = FocusManager.GetFocusedElement(list.XamlRoot);
                var item = list.ContainerFromIndex(index) as Control;
                Write($"{step} wanted index {index} top {top}, got {((focused is Control f) ? list.IndexFromContainer(f) : -1)} top {(item is null ? null : Top(item, list))}, offset {AncestorScroll(list.ItemsPanelRoot).VerticalOffset}");
                throw;
            }
        }

        static Point At(Control item, ListViewBase list) => item.TransformToVisual(list).TransformPoint(new Point(8, 8));

        window.OpenScanPage("songs");
        await Ready<SongsPage>();
        var songs = Part<ListView>("SongsList");
        songs.SelectedIndex = 454;
        var source = await FocusAsync(songs, 455);
        Check(Focused(source), "Initial focus is missing");
        var selected = ((TrackRow)songs.SelectedItem).Track.FilePath;
        var song = ((TrackRow)songs.Items[455]).Track;
        double songTop = Top(source, songs);
        // Perubahan pada halaman yang tetap terbuka, tanpa Back atau Enter.
        var earlier = tracks.Take(40).Select((t, i) => t with
        {
            FilePath = Path.Combine(root, $"added{i:D2}.flac"), Artist = "A", Title = $"Added {i:D2}"
        }).ToArray();
        db.UpsertTracks(earlier);
        App.TagEdits.MarkLibraryChanged();
        Check(songs.Items.Count == tracks.Length + earlier.Length, "Songs still shows the pre-scan list");
        Check(songs.SelectedIndex == 494 && ((TrackRow)songs.SelectedItem).Track.FilePath == selected,
            "Songs selected another row during refresh");
        await RestoredAsync(songs, 495, songTop, "Songs after insertion");
        db.DeleteTracks(earlier.Select(t => t.FilePath));
        App.TagEdits.MarkLibraryChanged();
        await Task.Delay(250); // Sertakan penyesuaian offset WinUI setelah daftar menyusut.
        await RestoredAsync(songs, 455, songTop, "Songs after removal");
        Write("Live Songs: selection and focus followed different files across 40 insertions and removals");
        window.ShowPage(typeof(AlbumDetailPage), db.FindAlbum(song));
        await Ready<AlbumDetailPage>();
        await window.BackForProfileAsync();
        await Ready<SongsPage>();
        songs = Part<ListView>("SongsList");
        Check((songs.SelectedItem as TrackRow)?.Track.FilePath == selected, "Songs lost selection");
        await RestoredAsync(songs, 455, songTop, "Songs");
        Write("Songs: separate selection and keyboard focus in a virtualized list");

        // Forward diikuti perubahan urutan. Indeks lama sekarang milik lagu lain.
        await window.ForwardForProfileAsync();
        await Ready<AlbumDetailPage>();
        db.DeleteTracks(new[] { ((TrackRow)songs.Items[0]).Track.FilePath });
        App.TagEdits.MarkLibraryChanged();
        await window.BackForProfileAsync();
        await Ready<SongsPage>();
        songs = Part<ListView>("SongsList");
        Check(songs.SelectedIndex == 453 && ((TrackRow)songs.SelectedItem).Track.FilePath == selected, "Selection used index");
        await RestoredAsync(songs, 454, songTop, "Songs after deletion above");
        var row = (TrackRow)songs.Items[454];
        Check(row.Track.FilePath == song.FilePath, "Focus used index");
        await OpenAlbumAsync(((SongsPage)frame.Content).ShowSongMenu(row, At((Control)songs.ContainerFromItem(row), songs))!);
        db.DeleteTracks(new[] { song.FilePath });
        App.TagEdits.MarkLibraryChanged();
        await window.BackForProfileAsync();
        await Ready<SongsPage>();
        songs = Part<ListView>("SongsList");
        Check((songs.SelectedItem as TrackRow)?.Track.FilePath == selected, "Other selection lost after deleting focus");
        Check(songs.ContainerFromIndex(454) is Control neighbour && !Focused(neighbour), "Deletion focused a neighbour");
        Write("Songs: Forward, changed order, menu and missing focus kept the other selection");

        // Fokus ada di kotak pencarian, bukan di daftar. Hapus pilihan bersama baris jauh di atasnya.
        var visible = await FocusAsync(songs, 400);
        var anchor = ((TrackRow)songs.Items[400]).Track.FilePath;
        double anchorTop = Top(visible, songs);
        window.FocusSearch();
        var typing = FocusManager.GetFocusedElement(songs.XamlRoot);
        db.DeleteTracks(new[] { selected, ((TrackRow)songs.Items[0]).Track.FilePath });
        App.TagEdits.MarkLibraryChanged();
        await WaitAsync(() => songs.ContainerFromIndex(399) is Control c && Math.Abs(Top(c, songs) - anchorTop) < 2,
            "Songs moved while typing");
        Check(songs.SelectedItem is null && ((TrackRow)songs.Items[399]).Track.FilePath == anchor &&
            ReferenceEquals(typing, FocusManager.GetFocusedElement(songs.XamlRoot)) && frame.CanGoForward,
            "Removing selection stole focus, changed Forward or selected a neighbour");
        Write("Live Songs: removed selection without stealing focus or discarding Forward");

        // Judul sama untuk dua artis. Paksa baca ulang setelah halaman detail.
        foreach (string tag in new[] { "albums", "recent" })
        {
            window.OpenScanPage(tag);
            await Ready<AlbumsPage>();
            var grid = Part<GridView>("AlbumGrid");
            var tile = await FocusAsync(grid, 64);
            var album = ((AlbumItem)grid.Items[64]).Summary;
            double top = Top(tile, grid);
            Invoke(tile);
            await Ready<AlbumDetailPage>();
            App.TagEdits.MarkLibraryChanged();
            await window.BackForProfileAsync();
            await Ready<AlbumsPage>();
            grid = Part<GridView>("AlbumGrid");
            await RestoredAsync(grid, 64, top, tag);
            Check(((AlbumItem)grid.Items[64]).Summary.Artist == album.Artist, "Wrong album artist");
            db.UpsertTracks(earlier);
            App.TagEdits.MarkLibraryChanged();
            int moved = grid.Items.IndexOf(grid.Items.OfType<AlbumItem>().Single(a =>
                a.Summary.Title == album.Title && a.Summary.Artist == album.Artist));
            Check(grid.Items.Count > 100, "New albums missing");
            await RestoredAsync(grid, moved, top, $"{tag} during scan");
            db.DeleteTracks(earlier.Select(t => t.FilePath));
            App.TagEdits.MarkLibraryChanged();
            await RestoredAsync(grid, 64, top, $"{tag} after removal");
            Write($"{tag}: album focus and grid position after reload");
        }

        for (int i = 0; i < 32; i++)
            db.CreatePlaylist($"List {i:D2}", DateTime.UtcNow);
        var paths = tracks.Skip(30).Take(100).Select(t => t.FilePath).ToList();
        paths.Insert(65, paths[3]);
        long id = db.CreatePlaylistWithTracks("List 25a", paths, DateTime.UtcNow)!.Value;
        window.OpenScanPage(MainWindow.AllPlaylistsTag);
        await Ready<AllPlaylistsPage>();
        var playlists = Part<GridView>("PlaylistGrid");
        int listIndex = playlists.Items.IndexOf(playlists.Items.OfType<PlaylistItem>().Single(p => p.Summary?.Id == id));
        var cover = await FocusAsync(playlists, listIndex);
        double listTop = Top(cover, playlists);
        Invoke(cover);
        await Ready<PlaylistPage>();
        var entries = Part<ListView>("TrackList");
        var duplicate = (TrackRow)entries.Items[65];
        Check(duplicate.Track.FilePath == ((TrackRow)entries.Items[3]).Track.FilePath, "Expected duplicate track");
        entries.SelectedItem = duplicate;
        var second = await FocusAsync(entries, 65);
        double entryTop = Top(second, entries);
        await OpenAlbumAsync(((PlaylistPage)frame.Content).ShowRowMenu(entries, At(second, entries), duplicate)!);
        App.Playlists.Remove(id, new[] { ((TrackRow)entries.Items[0]).PlaylistItemId!.Value });
        await window.BackForProfileAsync();
        await Ready<PlaylistPage>();
        entries = Part<ListView>("TrackList");
        Check(entries.SelectedIndex == 64 && ((TrackRow)entries.SelectedItem).PlaylistItemId == duplicate.PlaylistItemId,
            "Playlist selected the wrong occurrence");
        await RestoredAsync(entries, 64, entryTop, "Duplicate");
        var unavailable = ((TrackRow)entries.Items[0]).Track;
        db.DeleteTracks(new[] { unavailable.FilePath });
        App.TagEdits.MarkLibraryChanged();
        Check(entries.SelectedIndex == 63 && ((TrackRow)entries.SelectedItem).PlaylistItemId == duplicate.PlaylistItemId,
            "Live playlist refresh confused duplicates");
        await RestoredAsync(entries, 63, entryTop, "Live playlist");
        db.UpsertTracks(new[] { unavailable });
        App.TagEdits.MarkLibraryChanged();
        await RestoredAsync(entries, 64, entryTop, "Live playlist after file returned");
        await window.BackForProfileAsync();
        await Ready<AllPlaylistsPage>();
        await RestoredAsync(Part<GridView>("PlaylistGrid"), listIndex, listTop, "All Playlists");
        playlists = Part<GridView>("PlaylistGrid");
        App.TagEdits.MarkLibraryChanged();
        await RestoredAsync(playlists, listIndex, listTop, "Live All Playlists");
        await window.ForwardForProfileAsync();
        await Ready<PlaylistPage>();
        entries = Part<ListView>("TrackList");
        await RestoredAsync(entries, 64, entryTop, "Playlist Forward");
        await window.ForwardForProfileAsync();
        await Ready<AlbumDetailPage>();
        App.Playlists.Remove(id, new[] { duplicate.PlaylistItemId!.Value });
        await window.BackForProfileAsync();
        await Ready<PlaylistPage>();
        entries = Part<ListView>("TrackList");
        Check(entries.SelectedItem is null && entries.ContainerFromIndex(64) is Control other && !Focused(other),
            "Removed occurrence jumped to the other copy or an adjacent row");
        Write("Playlists: All Playlists, duplicate moved, Back/Forward and deleted occurrence");

        // Footer horizontal di dalam daftar vertikal yang panjang.
        var outer = AncestorScroll(entries.ItemsPanelRoot);
        await WaitAsync(() => outer.VerticalOffset > 0, "Playlist fallback offset missing");
        entries.ScrollIntoView(entries.Items[^1], ScrollIntoViewAlignment.Leading);
        var featured = Part<ListView>("FeaturedArtistsList");
        var strip = Part<ScrollViewer>("FeaturedScroller");
        await WaitAsync(() => strip.ScrollableWidth > 500, "Footer not measured");
        outer.ChangeView(null, outer.ScrollableHeight, null, true);
        await WaitAsync(() => Math.Abs(outer.VerticalOffset - outer.ScrollableHeight) < 2, "Cannot reach featured artists");
        strip.ChangeView(strip.ScrollableWidth / 2, null, null, true);
        await WaitAsync(() => strip.HorizontalOffset > 200 && featured.ContainerFromIndex(8) is Control,
            "Cannot scroll featured artists");
        double left = strip.HorizontalOffset;
        Invoke((Control)featured.ContainerFromIndex(8));
        await Ready<ArtistPage>();
        await window.BackForProfileAsync();
        await Ready<PlaylistPage>();
        outer = AncestorScroll(Part<ListView>("TrackList").ItemsPanelRoot);
        strip = Part<ScrollViewer>("FeaturedScroller");
        featured = Part<ListView>("FeaturedArtistsList");
        await WaitAsync(() => Math.Abs(outer.VerticalOffset - outer.ScrollableHeight) < 2
            && Math.Abs(strip.HorizontalOffset - left) < 2 && featured.ContainerFromIndex(8) is Control a && Focused(a),
            "Lost featured artist");
        Write("Playlist footer: horizontal position and artist focus");

        foreach (var favourite in tracks.Skip(50).Take(50))
            db.SetFavourite(favourite.FilePath, true, DateTime.UtcNow);
        App.Favourites.Reload();
        long smartId = db.CreateSmartPlaylist("By title", new SmartPlaylistRules(true,
            new[] { new SmartRule(SmartField.Title, SmartOperator.StartsWith, "Song") }), DateTime.UtcNow);
        foreach (string tag in new[] { "favourites", $"playlist:{smartId}" })
        {
            window.OpenScanPage(tag);
            await Ready<PlaylistPage>();
            entries = Part<ListView>("TrackList");
            int index = tag == "favourites" ? 31 : 320;
            entries.SelectedIndex = index;
            var chosen = (TrackRow)entries.SelectedItem;
            var cell = await FocusAsync(entries, index);
            double top = Top(cell, entries);
            await OpenAlbumAsync(((PlaylistPage)frame.Content).ShowRowMenu(entries, At(cell, entries), chosen)!);
            var removed = ((TrackRow)entries.Items[0]).Track;
            if (tag == "favourites") App.Favourites.Set(removed, false);
            else db.UpsertTracks(new[] { removed with { Title = "Excluded" } });
            await window.BackForProfileAsync();
            await Ready<PlaylistPage>();
            entries = Part<ListView>("TrackList");
            Check(entries.SelectedIndex == index - 1 && (entries.SelectedItem as TrackRow)?.Track.FilePath == chosen.Track.FilePath,
                "Wrong row after membership changed");
            await RestoredAsync(entries, index - 1, top, tag);
            var missing = ((TrackRow)entries.Items[0]).Track;
            db.DeleteTracks(new[] { missing.FilePath });
            App.TagEdits.MarkLibraryChanged();
            Check(entries.SelectedIndex == index - 2 && ((TrackRow)entries.SelectedItem).Track.FilePath == chosen.Track.FilePath,
                $"Live refresh lost {tag} selection");
            await RestoredAsync(entries, index - 2, top, $"Live {tag}");
            db.UpsertTracks(new[] { missing });
            App.TagEdits.MarkLibraryChanged();
            await RestoredAsync(entries, index - 1, top, $"Live {tag} after file returned");
        }
        Write("Favourite Songs and smart playlist: followed a track after the preceding row left");

        // Dua panel independen. Artis yang sama punya banyak album dan baris di luar viewport.
        string artistName = "Artist 070";
        var extras = Enumerable.Range(0, 24).Select(i => tracks[420] with
        {
            FilePath = Path.Combine(root, $"extra{i:D2}.flac"), Album = $"Extra {i / 2:D2}", Title = $"Extra {i:D2}"
        }).ToArray();
        db.UpsertTracks(extras);
        window.OpenScanPage("artists");
        await Ready<ArtistsPage>();
        var artists = Part<ListView>("ArtistList");
        var artist = artists.Items.OfType<ArtistItem>().Single(a => a.Summary.Name == artistName);
        int artistIndex = artists.Items.IndexOf(artist);
        artists.SelectedItem = artist;
        var artistRow = await FocusAsync(artists, artistIndex);
        double artistTop = Top(artistRow, artists);
        ScrollViewer Detail() => Part<ScrollViewer>("DetailScroller");
        Button? TitleButton() => (Part<ItemsRepeater>("AlbumRepeater").TryGetElement(6) as FrameworkElement)
            ?.FindName("AlbumTitleButton") as Button;
        await WaitAsync(() => Detail().ScrollableHeight > 1000, "Artist detail missing");
        Detail().ChangeView(null, Detail().ScrollableHeight / 2, null, true);
        await WaitAsync(() => TitleButton() is { ActualHeight: > 0 }, "Missing album title");
        var title = TitleButton()!;
        Detail().ChangeView(null, Detail().VerticalOffset + Top(title, Detail()) - 95, null, true);
        await WaitAsync(() => Math.Abs(Top(title, Detail()) - 95) < 2, "Could not position album title");
        Check(title.Focus(FocusState.Keyboard), "Album title focus failed");
        Invoke(title);
        await Ready<AlbumDetailPage>();
        AppSettings.Set("ArtistsSelected", "Artist 001");
        App.TagEdits.MarkLibraryChanged();
        await window.BackForProfileAsync();
        await Ready<ArtistsPage>();
        artists = Part<ListView>("ArtistList");
        Check((artists.SelectedItem as ArtistItem)?.Summary.Name == artistName, "Visit lost artist");
        await WaitAsync(() => artists.ContainerFromIndex(artistIndex) is Control a && Math.Abs(Top(a, artists) - artistTop) < 2
            && TitleButton() is { } b && Focused(b) && Math.Abs(Top(b, Detail()) - 95) < 2, "Artists lost either panel");
        Write("Artists: selected artist, two scroll positions and album title focus after reload");
        var latest = extras[0] with { Album = "A new album", FilePath = Path.Combine(root, "new-album.flac") };
        db.UpsertTracks(new[] { latest });
        App.TagEdits.MarkLibraryChanged();
        await WaitAsync(() => (Part<ItemsRepeater>("AlbumRepeater").TryGetElement(7) as FrameworkElement)
            ?.FindName("AlbumTitleButton") is Button b && Focused(b) && Math.Abs(Top(b, Detail()) - 95) < 2
            && artists.SelectedItem is ArtistItem a && a.Summary.Name == artistName, "New release moved artist detail");
        db.DeleteTracks(new[] { latest.FilePath });
        App.TagEdits.MarkLibraryChanged();
        await Task.Delay(300);
        var currentTitle = TitleButton();
        Check(currentTitle is not null && Focused(currentTitle) && Math.Abs(Top(currentTitle, Detail()) - 95) < 2,
            $"Removed release moved artist detail: top {(currentTitle is null ? null : Top(currentTitle, Detail()))}, " +
            $"focused {currentTitle is not null && Focused(currentTitle)}, offset {Detail().VerticalOffset}");

        // Menu lagu di dalam album. Template dibangun ulang saat kembali.
        static T? Child<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
        {
            if (root is T control && match(control)) return control;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (Child(VisualTreeHelper.GetChild(root, i), match) is { } found) return found;
            return null;
        }
        Button? More() => Part<ItemsRepeater>("AlbumRepeater").TryGetElement(6) is { } block
            ? Child<Button>(block, b => b.Name == "RowMoreButton") : null;
        var more = More()!;
        var rowPath = ((TrackRow)more.Tag).Track.FilePath;
        Invoke(more);
        MenuFlyoutItem? Go() => VisualTreeHelper.GetOpenPopupsForXamlRoot(frame.XamlRoot)
            .Select(p => Child<MenuFlyoutItem>(p.Child, i => i.Text == "Go to Album"))
            .FirstOrDefault(i => i is { IsLoaded: true });
        await WaitAsync(() => Go() is not null, "Artist row menu missing");
        Invoke(Go()!);
        await Ready<AlbumDetailPage>();
        App.TagEdits.MarkLibraryChanged();
        await window.BackForProfileAsync();
        await Ready<ArtistsPage>();
        await WaitAsync(() => More() is { Tag: TrackRow r } m && r.Track.FilePath == rowPath && Focused(m),
            "Artist track menu lost focus");
        Write("Artists: track menu focus after a second reload");

        var folders = Enumerable.Range(0, 34).Select(i => Path.Combine(root, $"Set {i:D2}")).ToArray();
        db.UpsertTracks(folders.Select((path, i) => tracks[i] with
        {
            FilePath = Path.Combine(path, "child.flac"), FolderPath = path
        }).Concat(Enumerable.Range(0, 90).Select(i => tracks[i] with
        {
            FilePath = Path.Combine(folders[22], $"song{i:D2}.flac"), FolderPath = folders[22]
        })).ToList());
        window.OpenScanPage("folder:" + root);
        await Ready<FolderPage>();
        var parent = (FolderPage)frame.Content;
        var subfolders = Part<GridView>("SubfolderGrid");
        var children = Part<ListView>("TrackList");
        var child = (GridViewItem)subfolders.ContainerFromIndex(22);
        var vertical = AncestorScroll(children.ItemsPanelRoot);
        vertical.ChangeView(null, Top(child, children) - 75, null, true);
        await WaitAsync(() => Math.Abs(Top(child, children) - 75) < 2, "Cannot scroll folder header");
        Check(child.Focus(FocusState.Keyboard), "Subfolder focus failed");
        AppSettings.Set("LibraryView.Folders.Sort", (int)BrowseSort.Title);
        AppSettings.Set("LibraryView.Folders.Descending", true);
        Invoke(child);
        await WaitAsync(() => frame.Content is FolderPage { IsLoaded: true } f && f != parent, "Subfolder did not open");
        var view = new BrowseOptions(BrowseSort.Title, true);
        Check(Part<LibraryViewMenu>("ViewMenu").Options == view, "Child did not take new defaults");
        var files = Part<ListView>("TrackList");
        Check(files.Items.Count == 91, "Wrong folder");
        files.SelectedIndex = 63;
        var fileRow = await FocusAsync(files, 63);
        double fileTop = Top(fileRow, files);
        AppSettings.Set("LibraryView.Folders.Favourites", true);
        await window.BackForProfileAsync();
        await Ready<FolderPage>();
        Check(Part<LibraryViewMenu>("ViewMenu").Options == new BrowseOptions(), "Parent inherited child view");
        await WaitAsync(() => Part<GridView>("SubfolderGrid").ContainerFromIndex(22) is Control c && Focused(c)
            && Math.Abs(Top(c, Part<ListView>("TrackList")) - 75) < 2, "Parent lost subfolder");
        await window.ForwardForProfileAsync();
        await Ready<FolderPage>();
        Check(Part<LibraryViewMenu>("ViewMenu").Options == view && Part<ListView>("TrackList").SelectedIndex == 63,
            "Forward lost child selection or ordering");
        await RestoredAsync(Part<ListView>("TrackList"), 63, fileTop, "Folder Forward");
        window.OpenScanPage("folder:" + root);
        await Ready<FolderPage>();
        Check(Part<LibraryViewMenu>("ViewMenu").Options.OnlyFavourites && frame.BackStackDepth == 0 && !frame.CanGoForward,
            "Returning to the sidebar overwrote current defaults or kept stale history");
        Write("Folders: parent tile and child selection, independent sort/filter, fresh sidebar visit");
        var filtered = Part<ListView>("TrackList");
        var liked = filtered.Items.Cast<TrackRow>().Select(r => r.Track).ToArray();
        Check(liked.Length > 20, "Expected favourite songs");
        filtered.SelectedIndex = 18;
        var likedRow = await FocusAsync(filtered, 18);
        double likedTop = Top(likedRow, filtered);
        db.DeleteTracks(new[] { liked[0].FilePath });
        App.TagEdits.MarkLibraryChanged();
        await RestoredAsync(filtered, 17, likedTop, "Filtered folder");
        Check(Part<LibraryViewMenu>("ViewMenu").Options == (view with { OnlyFavourites = true })
            && (filtered.SelectedItem as TrackRow)?.Track.FilePath == liked[18].FilePath, "Folder lost view options");
        db.DeleteTracks(liked.Skip(1).Select(t => t.FilePath));
        App.TagEdits.MarkLibraryChanged();
        Check(filtered.Items.Count == 0 && filtered.SelectedItem is null &&
            Part<TextBlock>("FilterEmptyText").Visibility == Visibility.Visible, "Folder counted missing favourites");
        db.UpsertTracks(liked);
        App.TagEdits.MarkLibraryChanged();
        Check(filtered.Items.Count == liked.Length && filtered.SelectedItem is null, "Folder lost returning favourites");
        Write("Live folders: filter, descending sort, empty state and returning favourites");

        // Ukuran kolom berubah saat album dibuka. Yang dipertahankan adalah kotak yang diklik.
        window.OpenScanPage("albums");
        await Ready<AlbumsPage>();
        var albumGrid = Part<GridView>("AlbumGrid");
        var tileBeforeResize = await FocusAsync(albumGrid, 60);
        double previousTop = Top(tileBeforeResize, albumGrid);
        double previousWidth = tileBeforeResize.ActualWidth;
        var size = window.AppWindow.ClientSize;
        double scale = frame.XamlRoot.RasterizationScale;
        Invoke(tileBeforeResize);
        await Ready<AlbumDetailPage>();
        window.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32((int)(940 * scale), size.Height));
        await WaitAsync(() => frame.XamlRoot.Size.Width < 950, "Cannot resize profile");
        await window.BackForProfileAsync();
        await Ready<AlbumsPage>();
        albumGrid = Part<GridView>("AlbumGrid");
        await RestoredAsync(albumGrid, 60, previousTop, "Resized album grid");
        Check(Math.Abs(((Control)albumGrid.ContainerFromIndex(60)).ActualWidth - previousWidth) > 2, "Grid did not reflow");
        window.AppWindow.ResizeClient(size);
        await WaitAsync(() => window.AppWindow.ClientSize.Width == size.Width, "Cannot reset window");
        Write("Albums: same tile and offset after changing column count");

        var tagged = tracks.Skip(120).Take(90).Select((t, i) => t with { Genre = $"Genre {i:D2}" }).ToArray();
        db.UpsertTracks(tagged);
        window.OpenScanPage("genres");
        await Ready<GenresPage>();
        var genres = Part<GridView>("GenreGrid");
        var genreTile = await FocusAsync(genres, 60);
        double genreTop = Top(genreTile, genres);
        db.DeleteTracks(tagged.Take(8).Select(t => t.FilePath));
        App.TagEdits.MarkLibraryChanged();
        await RestoredAsync(genres, 52, genreTop, "Live genres");
        Check(((GenreItem)genres.Items[52]).Summary.Name == "Genre 60", "Genre used old index");

        var playTime = DateTime.UtcNow;
        for (int i = 0; i < 24; i++) db.RecordPlay(tagged[20 + i].FilePath, playTime.AddMinutes(-i));
        window.OpenScanPage("mostplayed");
        await Ready<MostPlayedPage>();
        var ranked = Part<ListView>("TrackList");
        ranked.SelectedIndex = 14;
        var rankedPath = ((TrackRow)ranked.SelectedItem).Track.FilePath;
        db.DeleteTracks(new[] { ((TrackRow)ranked.Items[0]).Track.FilePath });
        App.TagEdits.MarkLibraryChanged();
        Check(ranked.SelectedIndex == 13 && (ranked.SelectedItem as TrackRow)?.Track.FilePath == rankedPath,
            "Most Played selected a different song");
        Write("Live genres and Most Played: followed shifted tiles and ranks");

        // Ujung ke ujung: scan sungguhan mengganti data simulasi dengan file WAV sementara.
        window.OpenScanPage("songs");
        await Ready<SongsPage>();
        songs = Part<ListView>("SongsList");
        var filesOnDisk = Enumerable.Range(0, 80).Select(i => Path.Combine(root, $"scan-{i:D2}.wav")).ToArray();
        foreach (var path in filesOnDisk) WriteSilence(path, 8000, 800);
        await LibraryScanState.ScanAsync(db);
        Check(songs.Items.Count == filesOnDisk.Length, $"Real scan did not refresh Songs: {LibraryScanState.Status}");
        songs.SelectedIndex = 51;
        var target = await FocusAsync(songs, 51);
        double targetTop = Top(target, songs);
        foreach (var path in filesOnDisk.Take(12)) File.Move(path, Path.Combine(Folder.FullName, Path.GetFileName(path)));
        await LibraryScanState.ScanAsync(db);
        Check(songs.SelectedIndex == 39 && (songs.SelectedItem as TrackRow)?.Track.FilePath == filesOnDisk[51],
            $"Scan changed selection: {LibraryScanState.Status}");
        await RestoredAsync(songs, 39, targetTop, "Scan removed files");
        foreach (var path in filesOnDisk.Take(12)) File.Move(Path.Combine(Folder.FullName, Path.GetFileName(path)), path);
        await LibraryScanState.ScanAsync(db);
        await RestoredAsync(songs, 51, targetTop, "Scan rediscovered files");
        Check(songs.SelectedIndex == 51 && App.Playback.CurrentTrack is null, "Rescan changed selection or playback");
        Write("Live scan: 80 silent files, 12 removed and restored, same selection, focus and scroll");
    }
}
