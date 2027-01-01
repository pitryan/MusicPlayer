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
using MusicPlayer.Library;
using MusicPlayer.Pages;
using MusicPlayer.ViewModels;
using Windows.Foundation;
using Windows.Graphics;

namespace MusicPlayer;

public sealed partial class MainWindow
{
    internal Frame FrameForProfile => ContentFrame;
    internal AutoSuggestBox SearchBoxForProfile => SearchBox;
    internal Button SearchBackForProfile => BackButton;
    internal Task SearchForProfileAsync(string text)
    {
        SearchBox.Text = text;
        return ShowSearchAsync(text);
    }
    internal Task BackForProfileAsync() => GoBackAsync();
    internal Task ForwardForProfileAsync() => GoForwardAsync();
    internal void TypeBeforeBackForProfile(string text)
    {
        SearchBox.Text = text;
        _searchTimer.Start();
    }
}

internal static partial class ScanPlaybackProfile
{
    private static async Task VerifySearchNavigationAsync(MainWindow window)
    {
        var db = App.Database;
        var frame = window.FrameForProfile;
        var box = window.SearchBoxForProfile;
        var root = Folder.CreateSubdirectory("Catalog").FullName;
        db.AddFolder(root);
        var tracks = Enumerable.Range(0, 80).Select(i => new Track
        {
            FilePath = Path.Combine(root, $"song{i}.flac"), FolderPath = root,
            Title = $"Song {i:D2}", Artist = $"Harbor 夜 {i / 5:D2}", Album = $"Record {i / 10:D2}",
            Duration = TimeSpan.FromMinutes(3), Codec = "FLAC"
        }).ToArray();
        db.UpsertTracks(tracks);
        foreach (var name in tracks.Select(t => t.Artist!).Distinct())
            db.SaveArtistInfo(new ArtistInfo(name) { FetchedUtc = DateTime.UtcNow });

        const string query = "Harbor 夜";
        SearchPage Page() => (SearchPage)frame.Content;
        T Part<T>(string name) where T : FrameworkElement => (T)Page().FindName(name);
        ScrollViewer Scroll() => (ScrollViewer)Page().Content;
        Task ReadyAsync() => WaitAsync(() =>
            frame.Content is SearchPage { IsLoaded: true } && Scroll().ViewportHeight > 0, "Search did not load");
        static void InvokeResult(FrameworkElement item)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        }
        double Top(FrameworkElement item) => item.TransformToVisual(Scroll()).TransformPoint(new Point()).Y;
        bool Focused(FrameworkElement item) => ReferenceEquals(FocusManager.GetFocusedElement(item.XamlRoot), item);
        bool InSearchBox()
        {
            var current = FocusManager.GetFocusedElement(box.XamlRoot) as DependencyObject;
            for (; current is not null; current = VisualTreeHelper.GetParent(current))
                if (ReferenceEquals(current, box))
                    return true;
            return false;
        }
        async Task FocusAtAsync(Control item, double top)
        {
            double target = item.TransformToVisual((UIElement)Scroll().Content).TransformPoint(new Point()).Y - top;
            Scroll().ChangeView(null, target, null, true);
            await WaitAsync(() => Math.Abs(Top(item) - top) < 2, $"Result did not scroll into view at {target}");
            Check(item.Focus(FocusState.Keyboard), "Cannot focus search result");
        }

        await window.SearchForProfileAsync("Har");
        await ReadyAsync();
        await window.SearchForProfileAsync(query);
        Check(frame.BackStackDepth == 0, "Each keystroke added a history entry");
        var albums = Part<GridView>("AlbumResults");
        await WaitAsync(() => albums.ContainerFromIndex(9) is GridViewItem { ActualWidth: > 0 }, "Album missing");
        var album = (AlbumItem)albums.Items[9];
        var tile = (GridViewItem)albums.ContainerFromIndex(9);
        await FocusAtAsync(tile, 100);
        double offset = Scroll().VerticalOffset;
        InvokeResult(tile);
        await WaitAsync(() => frame.Content is AlbumDetailPage { IsLoaded: true }, "Album did not open");
        await WaitAsync(() => window.SearchBackForProfile.ActualWidth > 0, "No Back button");
        InvokeResult(window.SearchBackForProfile);
        await ReadyAsync();
        var header = Part<TextBlock>("HeaderText").Text;
        Check(box.Text == query && header.Contains(query), $"Search split after Back. Box={box.Text}, header={header}");
        await WaitAsync(() => Math.Abs(Scroll().VerticalOffset - offset) < 2, "Album scroll position lost");
        var again = Part<GridView>("AlbumResults");
        var restored = again.Items.Cast<AlbumItem>().Single(a => a.Summary.Title == album.Summary.Title &&
            a.Summary.Artist == album.Summary.Artist);
        await WaitAsync(() => again.ContainerFromItem(restored) is GridViewItem cell && Focused(cell),
            "Focus did not return to the right album");
        Write($"Album: last query, same-title match, focus and {offset:F0} DIP restored");

        await window.SearchForProfileAsync(query);
        Check(frame.CanGoForward, "Identical query discarded Forward");
        await window.ForwardForProfileAsync();
        await WaitAsync(() => frame.Content is AlbumDetailPage { IsLoaded: true }, "Forward did not reopen detail");
        double scale = box.XamlRoot.RasterizationScale;
        window.AppWindow.ResizeClient(new SizeInt32((int)(940 * scale), (int)(650 * scale)));
        await WaitAsync(() => box.XamlRoot.Size.Width < 950, "Window did not shrink");
        window.TypeBeforeBackForProfile("Unfinished query");
        await window.BackForProfileAsync();
        await ReadyAsync();
        await Task.Delay(420); // Lalui jeda pencarian 300 ms, termasuk kemungkinan navigasi kedua.
        var narrow = (GridViewItem)Part<GridView>("AlbumResults").ContainerFromIndex(9);
        Check(Focused(narrow) && Math.Abs(Top(narrow) - 100) < 2 && box.Text == query &&
            Part<TextBlock>("HeaderText").Text.Contains(query),
            $"Resize or pending search changed Back, focus={Focused(narrow)}, top={Top(narrow)}, query={box.Text}");
        Write($"Forward, resize and stale input: same album at {Top(narrow):F0} DIP");

        var artistTile = (GridViewItem)Part<GridView>("ArtistResults").ContainerFromIndex(10);
        await FocusAtAsync(artistTile, 80);
        InvokeResult(artistTile);
        await WaitAsync(() => frame.Content is ArtistPage { IsLoaded: true }, "Artist did not open");
        await window.BackForProfileAsync();
        await ReadyAsync();
        var returnedArtist = (GridViewItem)Part<GridView>("ArtistResults").ContainerFromIndex(10);
        await WaitAsync(() => Focused(returnedArtist) && Math.Abs(Top(returnedArtist) - 80) < 2,
            "Lost artist focus or scroll");
        Write("Artist: keyboard focus and scroll restored");

        var list = Part<ListView>("SongResults");
        var row = (ListViewItem)list.ContainerFromIndex(18);
        var chosen = (Track)list.Items[18];
        await FocusAtAsync(row, 140);
        list.SelectedItem = chosen;
        var menu = Page().ShowSongMenu(chosen, row.TransformToVisual(list).TransformPoint(new Point(10, 10)))!;
        var go = menu.Items.OfType<MenuFlyoutItem>().Single(i => i.Text == "Go to Album");
        await WaitAsync(() => go.IsLoaded && go.ActualWidth > 0, "Song menu did not open");
        InvokeResult(go);
        await WaitAsync(() => frame.Content is AlbumDetailPage { IsLoaded: true }, "Go to Album did not open");
        db.DeleteTracks(new[] { ((Track)list.Items[0]).FilePath });
        db.UpsertTracks(new[] { chosen with { Title = "Edited in detail" } });
        App.TagEdits.MarkLibraryChanged();
        await window.BackForProfileAsync();
        await ReadyAsync();
        var shifted = Part<ListView>("SongResults");
        await WaitAsync(() => shifted.SelectedItem is Track t && t.FilePath == chosen.FilePath &&
            t.Title == "Edited in detail" && shifted.SelectedIndex == 17, "Selected song lost after reorder");
        var shiftedRow = (ListViewItem)shifted.ContainerFromIndex(17);
        await WaitAsync(() => Focused(shiftedRow) && Math.Abs(Top(shiftedRow) - 140) < 2, "Moved song lost focus");
        Write("Song: Go to Album, refreshed title, selection and focus followed the file from 18 to 17");

        await window.ForwardForProfileAsync();
        await WaitAsync(() => frame.Content is AlbumDetailPage { IsLoaded: true }, "Second Forward failed");
        db.DeleteTracks(new[] { chosen.FilePath });
        App.TagEdits.MarkLibraryChanged();
        await window.BackForProfileAsync();
        await ReadyAsync();
        await WaitAsync(InSearchBox, "Missing result did not return focus to search");
        Check(Part<ListView>("SongResults").SelectedItem is null, "Deletion selected a different song");
        Write("Missing song: returned to search without selecting a neighbour");

        double beforeRefresh = Scroll().VerticalOffset;
        var edited = (Track)Part<ListView>("SongResults").Items[1];
        db.UpsertTracks(new[] { edited with { Title = "Scanned title" } });
        App.TagEdits.MarkLibraryChanged();
        await window.SearchForProfileAsync(query);
        await WaitAsync(() => Part<ListView>("SongResults").Items[1] is Track { Title: "Scanned title" } &&
            Math.Abs(Scroll().VerticalOffset - beforeRefresh) < 2 && InSearchBox(), "Refresh lost context");
        Check(frame.CanGoForward, "Refresh discarded Forward");
        Write("Same query: refreshed changed data and kept Forward, search focus and offset");

        // Scan selesai saat hasil tetap terbuka. Fokus dan pilihan berada pada dua baris berbeda.
        var live = Part<ListView>("SongResults");
        var first = (Track)live.Items[0];
        var focusedSong = (Track)live.Items[25];
        var selectedSong = (Track)live.Items[26];
        live.SelectedItem = selectedSong;
        await FocusAtAsync((ListViewItem)live.ContainerFromIndex(25), 140);
        db.DeleteTracks(new[] { first.FilePath });
        App.TagEdits.MarkLibraryChanged();
        bool SameRows(int index) => live.Items[index] is Track t && t.FilePath == focusedSong.FilePath &&
            live.SelectedItem is Track s && s.FilePath == selectedSong.FilePath &&
            live.ContainerFromIndex(index) is ListViewItem item && Math.Abs(Top(item) - 140) < 2;
        await WaitAsync(() => SameRows(24) && Focused((ListViewItem)live.ContainerFromIndex(24)),
            "Live deletion lost search focus, selection or position");

        window.FocusSearch();
        await WaitAsync(InSearchBox, "Cannot focus search before refresh");
        box.Text = "Unsubmitted draft";
        db.UpsertTracks(new[] { first });
        App.TagEdits.MarkLibraryChanged();
        await WaitAsync(() => SameRows(25) && InSearchBox(), "Live insertion moved the view or stole search focus");
        Check(box.Text == "Unsubmitted draft" && Part<TextBlock>("HeaderText").Text.Contains(query)
            && frame.CanGoForward, "Live refresh overwrote the draft, submitted query or history");
        box.Text = query;
        await FocusAtAsync((ListViewItem)live.ContainerFromIndex(26), 140);
        db.DeleteTracks(new[] { selectedSong.FilePath });
        App.TagEdits.MarkLibraryChanged();
        await WaitAsync(() => InSearchBox() && live.SelectedItem is null && frame.CanGoForward,
            "Removing the focused result selected a neighbour or discarded Forward");
        Write("Live search: deletion, insertion, separate focus and selection, draft and missing result");

        await window.SearchForProfileAsync("Record 01");
        await WaitAsync(() => Scroll().VerticalOffset < 1, "New query kept the old scroll");
        Check(!frame.CanGoForward && !frame.CanGoBack && Part<ListView>("SongResults").SelectedItem is null,
            "New query kept an old detail or selection");
        await window.SearchForProfileAsync("");
        Check(Part<ListView>("SongResults").Items.Count == 0 && Part<GridView>("AlbumResults").Items.Count == 0 &&
            Part<GridView>("ArtistResults").Items.Count == 0, "Clearing left stale results");
        await window.SearchForProfileAsync(query);
        await WaitAsync(() => Scroll().ScrollableHeight > 0 &&
            Part<GridView>("AlbumResults").ContainerFromIndex(10) is GridViewItem { ActualWidth: > 0 },
            "Results did not reopen");
        Check(Scroll().VerticalOffset < 1 && db.GetRecentPlays().Count == 0 && App.Playback.CurrentTrack is null,
            "Search reset affected playback or position");
        Write("Refine, clear and restart: no stale Forward, scroll, selection or unintended playback");

        // Klik bagian sampul yang masih tampak di batas bawah. Jangan menggeser halaman saat fokus kembali.
        Scroll().UpdateLayout();
        var endTile = (GridViewItem)Part<GridView>("AlbumResults").ContainerFromIndex(10);
        double bottom = Scroll().ViewportHeight - 96;
        var edgeOffset = endTile.TransformToVisual((UIElement)Scroll().Content).TransformPoint(new Point()).Y - bottom;
        Scroll().ChangeView(null, edgeOffset, null, true);
        await WaitAsync(() => Math.Abs(Top(endTile) - bottom) < 2, "No partially visible album");
        await Task.Delay(300); // Permintaan scroll dari hasil lama tidak boleh menyusul kueri baru.
        Check(Math.Abs(Top(endTile) - bottom) < 2,
            $"No partially visible album: wanted {bottom} got {Top(endTile)}, offset {Scroll().VerticalOffset}/{edgeOffset}");
        InvokeResult(endTile);
        await WaitAsync(() => frame.Content is AlbumDetailPage { IsLoaded: true }, "Edge album did not open");
        await window.BackForProfileAsync();
        await ReadyAsync();
        var edge = (GridViewItem)Part<GridView>("AlbumResults").ContainerFromIndex(10);
        await WaitAsync(() => Focused(edge), "Partially visible album not focused");
        await Task.Delay(350); // Tunggu juga pengguliran otomatis WinUI setelah fokus berpindah.
        Check(Math.Abs(Scroll().VerticalOffset - edgeOffset) < 2,
            $"Partially visible result moved from {edgeOffset} to {Scroll().VerticalOffset}");
        Write("Partial album: preserved exact offset after focus settled");
    }
}
