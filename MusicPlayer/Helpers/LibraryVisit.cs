using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Controls;
using MusicPlayer.Library;
using MusicPlayer.ViewModels;
using Windows.Foundation;

namespace MusicPlayer.Helpers;

// Satu parameter per entri Frame, termasuk bila folder yang sama dibuka lagi lewat breadcrumb.
// Riwayat hanya menyimpan kunci dan posisi, bukan baris, bitmap, atau kontrol WinUI.
internal sealed class LibraryVisit(object? parameter = null)
{
    public object? Parameter { get; } = parameter;
    public BrowseOptions? Options { get; private set; }

    public static LibraryVisit From(object? parameter) => parameter as LibraryVisit ?? new(parameter);

    private readonly record struct Key(Type Kind, string? Name, string? Artist = null, long? Id = null)
    {
        public static Key? Of(object? item) => item switch
        {
            TrackRow row => new(typeof(TrackRow), row.Track.FilePath, Id: row.PlaylistItemId),
            AlbumItem album => new(typeof(AlbumItem), album.Summary.Title, album.Summary.Artist),
            ArtistItem artist => new(typeof(ArtistItem), artist.Summary.Name),
            PlaylistItem playlist => new(typeof(PlaylistItem), null, Id: playlist.Summary?.Id),
            FolderItem folder => new(typeof(FolderItem), folder.Summary.Path),
            GenreItem genre => new(typeof(GenreItem), genre.Summary.Name),
            _ => null,
        };

        public bool Matches(object? item) => Of(item) is { } other && Kind == other.Kind && Id == other.Id
            && string.Equals(Name, other.Name, Kind == typeof(AlbumItem) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
            && Artist == other.Artist;
    }

    private sealed record Position(double Offset, Key? Selection, Key? Anchor, double Top, bool Focus, double Horizontal,
        Key? Fallback, double FallbackTop);
    private Position? _position;
    private Key? _invoked;
    public string? SelectedArtist => _position?.Selection?.Name;
    public ArtistDetailPosition? ArtistDetail { get; set; }

    // Saat ItemClick atau menu dibuka, fokus bisa masih di baris lain atau sudah di popup.
    public void Invoked(object item) => _invoked = Key.Of(item);

    public void MenuOpened(object item, MenuFlyout? menu)
    {
        if (menu is null) return;
        Invoked(item);
        menu.Closed += (_, _) => _invoked = null;
    }

    private static ScrollViewer? Scroller(ListViewBase list)
    {
        for (DependencyObject? node = list.ItemsPanelRoot; node is not null && node != list; node = VisualTreeHelper.GetParent(node))
            if (node is ScrollViewer scroll)
                return scroll;
        return null;
    }

    private static (Key? Key, Control? Container) FocusedItem(ListViewBase list, ListViewBase? nested)
    {
        var node = FocusManager.GetFocusedElement(list.XamlRoot) as DependencyObject;
        for (; node is not null && node != list; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not SelectorItem item) continue;
            // Saat virtualisasi memakai ulang baris, Content bisa masih berisi lagu lama satu frame.
            // Baca item di indeks aktif sekarang. Hanya kunci item yang masuk riwayat.
            var owner = ItemsControl.ItemsControlFromItemContainer(item);
            if (owner is null || (owner != list && owner != nested)) break;
            int index = owner.IndexFromContainer(item);
            if (index >= 0 && index < owner.Items.Count)
                return (Key.Of(owner.Items[index]), item);
            break;
        }
        return default;
    }

    private static double ContentTop(Control item, ScrollViewer scroll) =>
        item.TransformToVisual((UIElement)scroll.Content).TransformPoint(new Point()).Y;

    private static ListViewBase Owner(ListViewBase list, ListViewBase? nested, Key key) =>
        nested is not null && (key.Kind == typeof(FolderItem) || key.Kind == typeof(ArtistItem)) ? nested : list;

    private static object? Find(ListViewBase list, Key key) => key.Matches(list.SelectedItem)
        ? list.SelectedItem
        : (list.ItemsSource as IEnumerable<object> ?? list.Items).FirstOrDefault(key.Matches);

    private static Control? Container(ListViewBase owner, Key key, bool realize)
    {
        if (Find(owner, key) is not { } item) return null;
        if (owner.ContainerFromItem(item) is Control { ActualHeight: > 0 } visible) return visible;
        if (!realize) return null;

        // Baris jauh di luar viewport belum tentu punya kontrol saat halaman selesai dimuat.
        owner.ScrollIntoView(item, ScrollIntoViewAlignment.Leading);
        owner.UpdateLayout();
        return owner.ContainerFromItem(item) as Control;
    }

    // Saat scan selesai, halaman tetap terbuka. Jangan timpa riwayat Frame atau mengambil
    // fokus dari menu yang masih terbuka. Ukur sumber baru sebelum menghitung posisi baris.
    public static void Refresh(ListViewBase list, Action reload, ListViewBase? nested = null, ScrollViewer? strip = null)
    {
        if (!list.IsLoaded)
        {
            reload();
            return;
        }
        var snapshot = new LibraryVisit();
        snapshot.Capture(list, nested: nested, strip: strip);
        // WinUI menyesuaikan offset lama terhadap panjang daftar baru ketika daftar
        // menyusut. Lepaskan dulu posisi lama dalam giliran UI yang sama.
        if (Scroller(list) is { VerticalOffset: > 0 } scroll)
            scroll.ChangeView(null, 0, null, true);
        reload();
        list.UpdateLayout();
        snapshot.Restore(list, nested, strip);
    }

    public void Capture(ListViewBase list, LibraryViewMenu? menu = null, ListViewBase? nested = null, ScrollViewer? strip = null)
    {
        var (target, container) = _invoked is { } key
            ? (key, Container(Owner(list, nested, key), key, realize: false))
            : FocusedItem(list, nested);
        _invoked = null;
        if (Scroller(list) is not { } scroll) return;

        Options = menu?.Options;
        var offset = scroll.VerticalOffset;
        var selection = list.SelectionMode == ListViewSelectionMode.None ? null : Key.Of(list.SelectedItem);
        double top = 0;
        bool focus = false;
        if (target is not null && container is { ActualHeight: > 0 })
        {
            top = ContentTop(container, scroll) - offset;
            focus = top < scroll.ViewportHeight && top + container.ActualHeight > 0;
        }
        // Saat fokus di luar daftar, pertahankan baris teratas. Simpan juga satu baris
        // cadangan jika item yang difokus hilang, tanpa memilih atau memfokuskan penggantinya.
        if (!focus) target = null;
        Key? fallback = null;
        double fallbackTop = 0;
        if (offset > 0)
        {
            int first = list.ItemsPanelRoot switch
            {
                ItemsStackPanel stack => stack.FirstVisibleIndex,
                ItemsWrapGrid grid => grid.FirstVisibleIndex,
                _ => -1,
            };
            for (int i = first; i >= 0 && i < first + 2 && i < list.Items.Count; i++)
            {
                if (list.ContainerFromIndex(i) is not Control visible || Key.Of(list.Items[i]) is not { } row
                    || row == target) continue;
                double y = ContentTop(visible, scroll) - offset;
                if (y >= scroll.ViewportHeight || y + visible.ActualHeight <= 0) continue;
                if (target is null)
                    (target, top) = (row, y);
                else
                {
                    (fallback, fallbackTop) = (row, y);
                    break;
                }
            }
        }
        _position = new(offset, selection, target, top, focus, strip?.HorizontalOffset ?? 0, fallback, fallbackTop);
    }

    public void Restore(ListViewBase list, ListViewBase? nested = null, ScrollViewer? strip = null)
    {
        if (_position is not { } saved || Scroller(list) is not { } scroll) return;
        if (saved.Selection is { } selection && list.SelectionMode != ListViewSelectionMode.None
            && !selection.Matches(list.SelectedItem) && Find(list, selection) is { } selected)
            list.SelectedItem = selected;

        // Footer playlist baru diukur setelah daftar mendekati baris terakhir.
        if (strip is { ActualWidth: 0 } && nested is { Items.Count: > 0 } &&
            (saved.Anchor?.Kind == typeof(ArtistItem) || saved.Offset > scroll.ScrollableHeight))
        {
            void Detach(object sender, RoutedEventArgs e)
            {
                strip.SizeChanged -= Measured;
                list.Unloaded -= Detach;
            }
            void Measured(object sender, SizeChangedEventArgs e)
            {
                if (e.NewSize.Width <= 0) return;
                Detach(list, e);
                list.DispatcherQueue.TryEnqueue(() =>
                {
                    if (list.IsLoaded && ReferenceEquals(_position, saved))
                        Restore(list, nested, strip);
                });
            }
            strip.SizeChanged += Measured;
            list.Unloaded += Detach;
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            return;
        }
        // Loaded bisa terpicu lagi tanpa navigasi. Terapkan satu kali saja untuk kunjungan ini.
        _position = null;
        double offset = saved.Offset;
        Control? focus = null;
        if (saved.Anchor is { } key &&
            Container(Owner(list, nested, key), key, realize: true) is { ActualHeight: > 0 } control)
        {
            double top = saved.Top;
            if (saved.Focus && (top >= scroll.ViewportHeight || top + control.ActualHeight <= 0))
                top = Math.Clamp(top, 0, Math.Max(0, scroll.ViewportHeight - control.ActualHeight));
            offset = ContentTop(control, scroll) - top;
            if (saved.Focus) focus = control;
        }
        else if (saved.Fallback is { } fallback && Container(list, fallback, realize: true) is { ActualHeight: > 0 } row)
            offset = ContentTop(row, scroll) - saved.FallbackTop;
        scroll.ChangeView(null, Math.Clamp(offset, 0, scroll.ScrollableHeight), null, true);
        strip?.ChangeView(Math.Min(saved.Horizontal, strip.ScrollableWidth), null, null, true);
        focus?.Focus(FocusState.Programmatic);
    }
}

internal sealed record ArtistDetailPosition(double Offset, string? Button, string? Artist, string? Album, string? FilePath);
