using System;
using System.Collections.Specialized;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MusicPlayer.Helpers;
using MusicPlayer.Services;
using MusicPlayer.ViewModels;

namespace MusicPlayer.Controls;

/// <summary>Playing Next dan History di panel kanan jendela utama.</summary>
public sealed partial class QueueView : UserControl
{
    private const int HistoryLimit = 100;
    private PlaybackService Playback => App.Playback;
    private bool IsHistoryTabSelected => QueueTabs.SelectedItem == HistoryTab;
    private bool _active;

    public QueueView()
    {
        InitializeComponent();
        Animations.AttachVisibilityFade(UpNextList, HistoryList, QueueModes, ClearQueueButton, QueueEmptyText);
        QueueTabs.SelectionChanged += QueueTabs_SelectionChanged;
    }

    // Tab dan posisi gulir tetap tersimpan. Saat tersembunyi, perubahan lagu tidak perlu membaca riwayat.
    internal void SetActive(bool active)
    {
        if (active == _active)
            return;
        _active = active;
        if (active)
        {
            Playback.UpNext.CollectionChanged += UpNext_CollectionChanged;
            Playback.PlayRecorded += Playback_PlayRecorded;
            if (IsHistoryTabSelected)
                LoadHistory();
            else
                UpdateQueueTexts();
        }
        else
        {
            Playback.UpNext.CollectionChanged -= UpNext_CollectionChanged;
            Playback.PlayRecorded -= Playback_PlayRecorded;
        }
    }

    private void UpNext_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateQueueTexts();

    private void Playback_PlayRecorded(object? sender, EventArgs e)
    {
        if (IsHistoryTabSelected)
            LoadHistory();
    }

    private void QueueTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        bool history = IsHistoryTabSelected;
        UpNextList.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        HistoryList.Visibility = history ? Visibility.Visible : Visibility.Collapsed;
        ClearQueueButton.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        QueueModes.Visibility = history ? Visibility.Collapsed : Visibility.Visible;

        if (history)
            LoadHistory();
        else
            UpdateQueueTexts();
    }

    private void UpdateQueueTexts()
    {
        if (IsHistoryTabSelected)
            return;

        int count = Playback.UpNext.Count;
        QueueCountText.Text = Formatters.Count(count, "song");
        QueueEmptyText.Text = "Nothing up next. Right-click a song and choose Play Next or Add to Queue.";
        QueueEmptyText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadHistory()
    {
        var plays = App.Database.GetRecentPlays(HistoryLimit);
        HistoryList.ItemsSource = plays.Select(p => new HistoryEntry(p)).ToList();

        QueueCountText.Text = plays.Count >= HistoryLimit ? $"Last {HistoryLimit} plays" : Formatters.Count(plays.Count, "play");
        QueueEmptyText.Text = "Songs you listen to appear here.";
        QueueEmptyText.Visibility = plays.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HistoryList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is HistoryEntry entry)
            entry.EnsureCover();
    }

    private void HistoryList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Putar lagu itu sekarang juga, tanpa mengubah Playing Next
        if ((e.OriginalSource as FrameworkElement)?.DataContext is HistoryEntry entry)
            Playback.PlayNow(entry.Track);
    }

    private void HistoryList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not HistoryEntry entry)
            return;

        var menu = new MenuFlyout();
        menu.Items.Add(TrackMenu.CreateItem("Play Now", "\uE768", () => Playback.PlayNow(entry.Track)));
        menu.Items.Add(TrackMenu.CreateItem("Play Next", "\uE893", () => Playback.PlayNext(entry.Track)));
        menu.Items.Add(TrackMenu.CreateItem("Add to Queue", "\uE710", () => Playback.AddToQueue(entry.Track)));
        TrackMenu.AddPlaylistItem(menu, [entry.Track]);
        TrackMenu.AddFavouriteItem(menu, entry.Track);
        TrackMenu.AddGoToItems(menu, entry.Track);
        TrackMenu.AddInfoItem(menu, [entry.Track]);
        menu.ShowAt(HistoryList, e.GetPosition(HistoryList));
    }

    private void ClearQueue_Click(object sender, RoutedEventArgs e) => Playback.ClearQueue();

    private void UpNextList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is QueueEntry entry)
            entry.EnsureCover();
    }

    private void UpNextList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is QueueEntry entry)
            Playback.PlayFromQueue(entry);
    }

    private void UpNextList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is QueueEntry entry)
            TrackMenu.ShowForQueueEntry(UpNextList, e.GetPosition(UpNextList), entry);
    }
}
