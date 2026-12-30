using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

namespace MusicPlayer.Pages;

/// <summary>Hasil pemeriksaan kualitas sumber seluruh library, dan tombol untuk memeriksa yang belum.</summary>
public sealed partial class QualityPage : Page
{
    private ObservableCollection<QualityRow> _rows = [];
    private readonly Dictionary<string, int> _indices = new(StringComparer.OrdinalIgnoreCase);
    private QualityResults? _results;
    private Dictionary<string, (Track Track, QualityReport Report)>? _loading;

    public QualityPage()
    {
        InitializeComponent();
        Animations.AttachVisibilityFade(DetailPanel);
    }

    private bool ShowAll => FilterTabs.SelectedItem == AllTab;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.QualityChecks.Checked += QualityChecks_Checked;
        App.QualityChecks.ScanProgressChanged += QualityChecks_ScanProgressChanged;
        App.TagEdits.LibraryChanged += Library_Changed;
        _ = LoadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.QualityChecks.Checked -= QualityChecks_Checked;
        App.QualityChecks.ScanProgressChanged -= QualityChecks_ScanProgressChanged;
        App.TagEdits.LibraryChanged -= Library_Changed;
        _loading = null;
        _results = null;
        QualityList.ItemsSource = null;
        _rows = [];
        _indices.Clear();
    }

    private void Library_Changed(object? sender, EventArgs e) => _ = LoadAsync();

    private async Task LoadAsync()
    {
        if (_loading is not null)
            return;
        // Pemeriksaan yang sudah berjalan boleh menyelesaikan lagu selama pembacaan database.
        var updates = _loading = new(StringComparer.OrdinalIgnoreCase);
        if (_results is null)
        {
            EmptyText.Text = "Loading results…";
            EmptyText.Visibility = Visibility.Visible;
        }
        ShowScanState();
        try
        {
            QualityResults results;
            int version;
            do
            {
                version = App.TagEdits.Version;
                results = await Task.Run(() => new QualityResults(App.Database.GetTracks(), App.Database.GetQualityReports()));
                if (_loading != updates)
                    return;
            }
            while (version != App.TagEdits.Version);
            foreach (var (track, report) in updates.Values)
                results.Update(track, report);
            _results = results;
            RebuildRows();
        }
        catch (Exception ex)
        {
            if (_loading != updates)
                return;
            _results = null;
            QualityList.ItemsSource = null;
            _rows = [];
            _indices.Clear();
            SummaryText.Text = "";
            DetailPanel.Visibility = Visibility.Collapsed;
            EmptyText.Text = $"Couldn't load the results. {ex.Message}";
            EmptyText.Visibility = Visibility.Visible;
        }
        _loading = null;
        ShowScanState();
    }

    private void RebuildRows()
    {
        if (_results is null)
            return;

        string? selected = (QualityList.SelectedItem as QualityRow)?.Track.FilePath;
        bool all = ShowAll;
        var rows = new ObservableCollection<QualityRow>();
        _indices.Clear();
        foreach (var (track, report) in _results.CheckedSongs)
        {
            if (all || Formatters.IsSuspicious(report, track))
            {
                _indices[track.FilePath] = rows.Count;
                rows.Add(new QualityRow(track, report));
            }
        }
        QualityList.ItemsSource = _rows = rows;
        if (selected is not null && _indices.TryGetValue(selected, out int index))
            QualityList.SelectedIndex = index;
        else
            DetailPanel.Visibility = Visibility.Collapsed;
        ShowSummary(_results);
    }

    private void ShowSummary(QualityResults results)
    {
        var parts = new List<string> { $"{Formatters.Count(results.CheckedCount, "song")} checked" };
        if (results.Upsampled > 0)
            parts.Add($"{results.Upsampled} upsampled");
        if (results.Lossy > 0)
            parts.Add($"{results.Lossy} likely from lossy");
        if (results.Padded > 0)
            parts.Add($"{results.Padded} with unused bits");
        if (results.Pending > 0)
            parts.Add($"{results.Pending} not checked yet");
        SummaryText.Text = string.Join(" · ", parts);

        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = results.CheckedCount == 0
            ? "No songs have been checked yet. Click Check Library to check your lossless songs in the background."
            : ShowAll ? "No checked songs." : "Nothing suspicious so far.";
    }

    private void ShowScanState()
    {
        var checks = App.QualityChecks;
        bool scanning = checks.IsScanning;
        ScanRing.IsActive = scanning;
        ScanRing.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        ScanButton.Content = scanning ? "Stop" : _results is null && _loading is null ? "Retry" : "Check Library";
        ScanButton.IsEnabled = scanning || _loading is null;
        if (scanning)
            ScanText.Text = checks.ScanTotal == 0 ? "Preparing…" : $"Checking {Math.Min(checks.ScanDone + 1, checks.ScanTotal)} of {checks.ScanTotal}…";
        else if (_results is { Pending: 0, CheckedCount: > 0 })
            ScanText.Text = "All lossless songs are checked.";
        else
            ScanText.Text = checks.ScanFailed > 0 ? $"Couldn't check {Formatters.Count(checks.ScanFailed, "song")}." : "";
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (App.QualityChecks.IsScanning)
        {
            App.QualityChecks.StopScan();
            return;
        }
        if (_results is null)
        {
            await LoadAsync();
            return;
        }
        try
        {
            await App.QualityChecks.ScanLibraryAsync();
        }
        catch (Exception)
        {
            ScanText.Text = "Couldn't check the library. Try again.";
        }
    }

    private void QualityChecks_ScanProgressChanged(object? sender, EventArgs e) => ShowScanState();

    private void QualityChecks_Checked(object? sender, (Track Track, QualityReport Report) result)
    {
        var (track, report) = result;
        if (_loading is not null)
        {
            _loading[track.FilePath] = result;
            return;
        }
        if (_results is null || !_results.Update(track, report))
            return;

        bool visible = ShowAll || Formatters.IsSuspicious(report, track);
        if (_indices.TryGetValue(track.FilePath, out int index))
        {
            if (visible)
            {
                bool selected = QualityList.SelectedIndex == index;
                _rows[index] = new QualityRow(track, report);
                if (selected)
                    QualityList.SelectedItem = _rows[index];
            }
            else
            {
                _rows.RemoveAt(index);
                _indices.Remove(track.FilePath);
                for (int i = index; i < _rows.Count; i++)
                    _indices[_rows[i].Track.FilePath] = i;
            }
        }
        else if (visible)
        {
            _indices[track.FilePath] = _rows.Count;
            _rows.Add(new QualityRow(track, report));
        }
        ShowSummary(_results);
        ShowScanState();
    }

    private void FilterTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        RebuildRows();

    private void QualityList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QualityList.SelectedItem is not QualityRow row)
        {
            DetailPanel.Visibility = Visibility.Collapsed;
            return;
        }

        // Daftar hanya memuat ringkasan; spektrum lengkap diambil dari database saat dipilih
        var report = App.QualityChecks.Cached(row.Track);
        DetailPanel.Visibility = Visibility.Visible;
        DetailTitleText.Text = $"{row.Title} — {row.Track.DisplayArtist}";
        DetailFormatText.Text = row.FormatText;
        DetailVerdictText.Text = row.VerdictText;
        DetailText.Text = Formatters.SourceDetailText(report ?? row.Report, row.Track);
        DetailChart.Visibility = report is null ? Visibility.Collapsed : Visibility.Visible;
        if (report is not null)
            DetailChart.Show(report);
    }

    private void QualityList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is QualityRow row)
            row.EnsureCover();
    }

    private void QualityList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Klik dua kali: putar lagu itu, dengan daftar ini sebagai antrean
        if ((e.OriginalSource as FrameworkElement)?.DataContext is QualityRow row)
            App.Playback.PlayQueue(_rows.Select(r => r.Track).ToList(), _rows.IndexOf(row));
    }

    private void QualityList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is QualityRow row)
            TrackMenu.Show(QualityList, e.GetPosition(QualityList), _rows.Select(r => r.Track).ToList(), _rows.IndexOf(row));
    }
}
