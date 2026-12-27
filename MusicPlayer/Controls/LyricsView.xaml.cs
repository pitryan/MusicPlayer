using System;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Helpers;
using MusicPlayer.Library;
using MusicPlayer.Services;

namespace MusicPlayer.Controls;

/// <summary>
/// Lirik lagu yang sedang diputar. Lirik bertanda waktu: baris aktif menyala dan digulir ke posisi
/// <see cref="ActiveLinePosition"/>, baris lain redup, dan setiap baris bisa diklik. Lirik biasa: teks yang bisa digulir.
/// Isinya diambil dari <see cref="App.Lyrics"/>, jadi panel utama dan layar penuh selalu sama.
/// </summary>
public sealed partial class LyricsView : UserControl
{
    // Selama lagu berbunyi, baris aktif dihitung ulang 10 kali per detik. Dimajukan 0,1 detik supaya jeda timer tidak membuat
    // baris menyala sesudah mulai dinyanyikan.
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan HighlightLead = TimeSpan.FromMilliseconds(100);

    // Setelah pengguna menggulir sendiri, lirik tidak digulir otomatis selama ini, supaya bisa dibaca dengan tenang
    private static readonly TimeSpan BrowseHold = TimeSpan.FromSeconds(4);

    // Indikator memuat baru muncul kalau pencarian lebih lama dari ini, supaya tidak berkedip untuk lirik dari file
    private static readonly TimeSpan LoadingRingDelay = TimeSpan.FromMilliseconds(400);

    private const double DimOpacity = 0.35;

    // Ukuran baris yang tidak sedang dinyanyikan, relatif terhadap baris aktif
    private static readonly Vector3 InactiveScale = new(0.95f, 0.95f, 1f);
    private const double PlainOpacity = 0.9;

    private readonly LyricsController _lyrics = App.Lyrics;
    private readonly PlaybackService _playback = App.Playback;
    private readonly DispatcherQueueTimer _timer;
    private readonly List<FrameworkElement> _rows = [];
    private int _hoveredIndex = -1;

    // Latar baris saat kursor di atasnya: tanda bahwa baris itu bisa diklik. Latar transparan (bukan kosong) supaya
    // seluruh baris, termasuk sela di antara kata, bisa diklik.
    private readonly SolidColorBrush _rowBackground = new(Colors.Transparent);
    private readonly SolidColorBrush _rowHoverBackground = new(ColorHelper.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));

    // Tombol terjemahan menyala (latar terang, ikon gelap) selama ada lapisan yang tampil, seperti Apple Music
    private readonly SolidColorBrush _layersOnBackground = new(ColorHelper.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _layersOnForeground = new(ColorHelper.FromArgb(0xFF, 0x1C, 0x1C, 0x1C));
    private readonly SolidColorBrush _layersOffBackground = new(ColorHelper.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _layersOffForeground = new(Colors.White);
    private readonly SolidColorBrush _layersOpenBackground = new(ColorHelper.FromArgb(0xE6, 255, 255, 255));
    private readonly SolidColorBrush _layersOpenForeground = new(ColorHelper.FromArgb(255, 32, 32, 34));
    private bool _layersMenuOpen;

    private Lyrics? _shown;
    private bool _hasReading;
    private bool _hasTranslation;
    private TextBlock? _footer;
    private int _activeIndex = -1;
    private DateTime _browseUntil = DateTime.MinValue;
    private bool _recenterPending;
    private LyricsState _lastState = LyricsState.Idle;
    private DateTime _loadingSince;
    private bool _isLoaded;
    private bool _isActive;
    private bool _isRunning;
    private XamlRoot? _host;

    public LyricsView()
    {
        InitializeComponent();
        Animations.AttachButtonFeedback(LayersButton);
        Animations.AttachVisibilityFade(MessagePanel, LoadingRing, LayersButton, EditButton);
        // Pengguna bisa menggulir sendiri sebelum animasi pertama dimulai.
        ElementCompositionPreview.SetIsTranslationEnabled(LinesPanel, true);

        _timer = DispatcherQueue.CreateTimer();

        Loaded += (_, _) =>
        {
            if (IsFullScreen)
            {
                Toolbar.VerticalAlignment = VerticalAlignment.Bottom;
                Toolbar.Margin = new Thickness(0, 0, 0, 16);
                LayersButton.Width = 56;
                LayersButton.Height = 34;
                LayersButton.CornerRadius = new CornerRadius(6);
                LayersButton.Flyout.Placement = FlyoutPlacementMode.TopEdgeAlignedRight;
                _layersOnBackground.Color = ColorHelper.FromArgb(0x55, 255, 255, 255);
                _layersOnForeground.Color = Colors.White;
                _layersOffBackground.Color = ColorHelper.FromArgb(0x28, 255, 255, 255);
            }
            _isLoaded = true;
            UpdateRunning();
            LyricsDisplay.Changed += OnDisplayChanged;
        };
        Unloaded += (_, _) =>
        {
            _isLoaded = false;
            UpdateRunning();
            LyricsDisplay.Changed -= OnDisplayChanged;
        };

        // ScrollViewer menangani sendiri roda mouse dan seret, jadi event-nya didengar dengan handledEventsToo.
        // Klik baris juga diawali PointerPressed, tapi Row_Tapped langsung membatalkan mode membaca ini.
        Scroller.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => StartBrowsing()), true);
        Scroller.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => StartBrowsing()), true);
        Scroller.DirectManipulationStarted += (_, _) => StartBrowsing();
    }

    /// <summary>Ukuran huruf baris lirik utama.</summary>
    public double LineFontSize { get; set; } = 22;

    /// <summary>Posisi baris aktif dari atas, sebagai bagian dari tinggi tampilan: 0,3 berarti sepertiga atas.</summary>
    public double ActiveLinePosition { get; set; } = 0.3;

    /// <summary>
    /// True untuk layar penuh: makin jauh dari baris aktif, makin redup, dan baris yang sudah lewat hampir hilang.
    /// False: semua baris selain baris aktif sama redupnya.
    /// </summary>
    public bool FadeByDistance { get; set; }

    /// <summary>
    /// True di jendela utama: tombol pensil dan Add Lyrics membuka editor lirik. MiniPlayer dan layar penuh hanya
    /// menampilkan lirik.
    /// </summary>
    public bool ShowEditButton { get; set; } = true;

    public bool IsFullScreen { get; set; }

    /// <summary>
    /// True selama tampilan ini dibuka pengguna (panel lirik atau lirik di layar penuh). Hanya saat aktif lirik dicari
    /// dan baris aktif diperbarui.
    /// </summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            UpdateRunning();
        }
    }

    private void UpdateRunning()
    {
        bool run = _isLoaded && _isActive;
        if (run == _isRunning)
            return;

        _isRunning = run;
        if (run)
        {
            _host = XamlRoot;
            _host.Changed += OnHostChanged;
            _timer.Tick += OnTick;
            _playback.PropertyChanged += OnPlaybackChanged;
            _lyrics.Changed += OnLyricsChanged;
            _lyrics.AddViewer(); // bisa langsung memicu Changed, misalnya mulai mencari lirik
            Render();
        }
        else
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
            if (_host is not null)
                _host.Changed -= OnHostChanged;
            _host = null;
            _playback.PropertyChanged -= OnPlaybackChanged;
            _lyrics.Changed -= OnLyricsChanged;
            _lyrics.RemoveViewer();
        }
    }

    private void OnLyricsChanged(object? sender, EventArgs e) => Render();

    private void OnHostChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateTimer();

    private void OnPlaybackChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackService.IsPlaying))
            UpdateTimer();
        else if (e.PropertyName == nameof(PlaybackService.PositionSeconds) && !_playback.IsPlaying && _host?.IsHostVisible == true)
            UpdateActiveLine(force: false); // Seek saat dijeda, tanpa menunggu lagu diputar lagi.
    }

    // Cara baca atau terjemahan dinyalakan/dimatikan (di panel ini atau panel lirik lain): baris digambar ulang
    private void OnDisplayChanged(object? sender, EventArgs e)
    {
        _shown = null;
        Render();
    }

    // Isi menu disesuaikan saat dibuka: "Hide" untuk lapisan yang sedang tampil, "Show" untuk yang tersembunyi
    private void LayersMenu_Opening(object sender, object e)
    {
        _layersMenuOpen = true;
        UpdateLayersButton();
    }

    private void LayersMenu_Closed(object sender, object e)
    {
        _layersMenuOpen = false;
        UpdateLayersButton();
    }

    private static void UpdateLayerItems(MenuFlyoutItem showItem, MenuFlyoutItem hideItem, bool available, bool enabled)
    {
        bool hide = available && enabled;
        showItem.IsEnabled = available;
        showItem.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        hideItem.Visibility = hide ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ReadingItem_Click(object sender, RoutedEventArgs e) => LyricsDisplay.ShowReading = !LyricsDisplay.ShowReading;

    private void TranslationItem_Click(object sender, RoutedEventArgs e) => LyricsDisplay.ShowTranslation = !LyricsDisplay.ShowTranslation;

    // Editor lirik di jendela utama (MiniPlayer dan layar penuh ikut ditutup oleh ShowPage)
    private void EditButton_Click(object sender, RoutedEventArgs e)
    {
        if (App.Playback.CurrentTrack is { } track)
            App.MainWindow.ShowPage(typeof(Pages.LyricsEditorPage), track);
    }

    /// <summary>
    /// Di layar penuh tombol tetap terlihat redup jika lirik hanya berisi teks asli.
    /// </summary>
    private void UpdateToolbar(Lyrics? lyrics)
    {
        _hasReading = lyrics?.Lines.Any(l => l.Reading is not null) == true;
        _hasTranslation = lyrics?.Lines.Any(l => l.Translation is not null) == true;
        LayersButton.IsEnabled = _hasReading || _hasTranslation;
        LayersButton.Visibility = LayersButton.IsEnabled || (IsFullScreen && lyrics is not null)
            ? Visibility.Visible : Visibility.Collapsed;
        EditButton.Visibility = ShowEditButton && lyrics is not null ? Visibility.Visible : Visibility.Collapsed;
        UpdateLayersButton();
    }

    private void UpdateLayersButton()
    {
        if (_layersMenuOpen)
        {
            UpdateLayerItems(ShowTranslationItem, HideTranslationItem, _hasTranslation, LyricsDisplay.ShowTranslation);
            UpdateLayerItems(ShowReadingItem, HideReadingItem, _hasReading, LyricsDisplay.ShowReading);
            LayersButton.Background = _layersOpenBackground;
            LayersButton.Foreground = _layersOpenForeground;
            return;
        }

        bool showing = (_hasReading && LyricsDisplay.ShowReading) || (_hasTranslation && LyricsDisplay.ShowTranslation);
        LayersButton.Background = showing ? _layersOnBackground : _layersOffBackground;
        LayersButton.Foreground = showing ? _layersOnForeground : _layersOffForeground;
    }

    private void Render()
    {
        var state = _lyrics.State;
        if (state == LyricsState.Loading && _lastState != LyricsState.Loading)
            _loadingSince = DateTime.UtcNow;
        _lastState = state;

        var current = state == LyricsState.Ready ? _lyrics.Current : null;
        if (!ReferenceEquals(current?.Lyrics, _shown))
            BuildRows(current?.Lyrics);

        if (current is not null)
            UpdateFooter();

        ShowMessage(state);
        UpdateTimer();
    }

    private void ShowMessage(LyricsState state)
    {
        (string title, string detail) = state switch
        {
            LyricsState.Idle => ("Lyrics", "Play a song to see its lyrics here."),
            LyricsState.NotFound => ("No lyrics for this song", ShowEditButton
                ? "Add them yourself with Add Lyrics, or put a .lrc file with the same name next to the song file."
                : "Add them with Add Lyrics in the main window, or put a .lrc file with the same name next to the song file."),
            LyricsState.Instrumental => ("Instrumental", "LRCLIB lists this song as instrumental."),
            LyricsState.Unavailable => ("Couldn't look up lyrics",
                $"{_lyrics.ErrorMessage} Check your internet connection, then try again.".Trim()),
            _ => ("", ""),
        };

        MessageTitle.Text = title;
        MessageDetail.Text = detail;
        MessagePanel.Visibility = title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Tidak bisa dihubungi: coba lagi. Tidak ada lirik atau instrumental: cari lagi tanpa hasil yang tersimpan.
        RetryButton.Content = state == LyricsState.Unavailable ? "Try Again" : "Search Again";
        RetryButton.Visibility = state is LyricsState.Unavailable or LyricsState.NotFound or LyricsState.Instrumental
            ? Visibility.Visible
            : Visibility.Collapsed;
        AddLyricsButton.Visibility = ShowEditButton
            && state is LyricsState.NotFound or LyricsState.Instrumental or LyricsState.Unavailable
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // Tetap terima hasil pencarian dan seek selama jeda. Hanya lirik sinkron yang sedang
    // berjalan perlu timer berulang. Indikator memuat dan akhir gulir manual cukup sekali.
    private void UpdateTimer()
    {
        _timer.Stop();
        if (!_isRunning || _host?.IsHostVisible != true)
            return;

        bool loading = _lyrics.State == LyricsState.Loading;
        var delay = _loadingSince + LoadingRingDelay - DateTime.UtcNow;
        bool show = loading && delay <= TimeSpan.Zero;
        LoadingRing.IsActive = show;
        LoadingRing.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (loading && !show)
        {
            ScheduleTick(delay);
            return;
        }

        if (_shown is not { IsSynced: true })
            return;

        UpdateActiveLine(force: false);
        if (_playback.IsPlaying)
            ScheduleTick(TickInterval, repeat: true);
        else if (_recenterPending)
            ScheduleTick(_browseUntil - DateTime.UtcNow);
    }

    private void ScheduleTick(TimeSpan delay, bool repeat = false)
    {
        _timer.IsRepeating = repeat;
        _timer.Interval = delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(1);
        _timer.Start();
    }

    private void BuildRows(Lyrics? lyrics)
    {
        StopScrollAnimation();
        _shown = lyrics;
        UpdateToolbar(lyrics);
        if (lyrics is not null && App.Playback.CurrentTrack is { } track)
            _ = LoadCreditsAsync(track.FilePath);
        _hoveredIndex = -1;
        _rows.Clear();
        LinesPanel.Children.Clear();
        _footer = null;
        _activeIndex = -1;
        _browseUntil = DateTime.MinValue;
        _recenterPending = false;
        if (lyrics is null)
            return;

        for (int i = 0; i < lyrics.Lines.Count; i++)
        {
            var row = CreateRow(lyrics.Lines[i], i, lyrics.IsSynced);
            _rows.Add(row);
            LinesPanel.Children.Add(row);
        }

        // Keterangan asal lirik di paling bawah, seperti nama penulis lagu di Apple Music
        _footer = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.6,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, LineFontSize, 12, 0),
        };
        LinesPanel.Children.Add(_footer);

        UpdatePadding();
        _activeIndex = lyrics.IndexAt(_playback.Position + HighlightLead);
        // Ukur tinggi dulu agar pusat skala mengikuti baris yang membungkus dan lapisan terjemahan.
        Scroller.UpdateLayout();
        ApplyFocus(0, _rows.Count - 1);
        if (lyrics.IsSynced)
            ScrollToActive(animate: false);
        else
            Scroller.ChangeView(null, 0, null, true);
    }

    private FrameworkElement CreateRow(LyricLine line, int index, bool synced)
    {
        // Pemisah bait di lirik biasa: cukup ruang kosong
        if (!synced && line.IsBlank)
            return new Border { Height = LineFontSize * 0.7 };

        bool pause = line.IsBlank || line.IsDotMarker;
        var content = new StackPanel { Spacing = IsFullScreen ? 0 : 2 };
        content.Children.Add(new TextBlock
        {
            // Baris kosong di lirik bertanda waktu adalah jeda instrumental
            Text = pause ? "•  •  •" : line.Text,
            FontSize = LineFontSize,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
        });
        if (!pause)
        {
            if (LyricsDisplay.ShowReading && line.Reading is { } reading)
                content.Children.Add(SmallLine(reading, FontWeights.SemiBold));
            foreach (string extra in line.Extra)
                content.Children.Add(SmallLine(extra, FontWeights.SemiBold));
            if (LyricsDisplay.ShowTranslation && line.Translation is { } translation)
            {
                var translated = SmallLine(translation, IsFullScreen ? FontWeights.SemiBold : FontWeights.Normal);
                if (IsFullScreen)
                    translated.Margin = new Thickness(0, 28, 0, 0);
                content.Children.Add(translated);
            }
        }

        double vertical = IsFullScreen ? 16 : Math.Round(LineFontSize * 0.35);
        var row = new Border
        {
            Child = content,
            Padding = new Thickness(12, vertical, 12, vertical),
            CornerRadius = new CornerRadius(8),
            Background = _rowBackground,
            Tag = index,
        };

        if (synced)
        {
            row.Tapped += Row_Tapped;
            row.PointerEntered += (_, _) =>
            {
                _hoveredIndex = index;
                row.Background = _rowHoverBackground;
                row.Opacity = OpacityFor(index);
            };
            row.PointerExited += (_, _) =>
            {
                if (_hoveredIndex == index)
                    _hoveredIndex = -1;
                row.Background = _rowBackground;
                row.Opacity = OpacityFor(index);
            };
        }
        return row;
    }

    /// <summary>
    /// Lirik bertanda waktu diberi ruang kosong di atas dan bawah, supaya baris pertama dan terakhir pun bisa digulir
    /// sampai ke posisi baris aktif. Lirik biasa diberi ruang di atas untuk tombol di kanan atas, supaya baris
    /// pertamanya tidak tertutup.
    /// </summary>
    private void UpdatePadding()
    {
        double height = Scroller.ActualHeight;
        bool hasToolbar = LayersButton.Visibility == Visibility.Visible || EditButton.Visibility == Visibility.Visible;
        LinesPanel.Padding = _shown is { IsSynced: true } && height > 0
            ? new Thickness(0, height * ActiveLinePosition, 0, height * (1 - ActiveLinePosition))
            : new Thickness(0, hasToolbar && !IsFullScreen ? 64 : 16, 0,
                hasToolbar && IsFullScreen ? 64 : 24);
    }

    private void Scroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Misalnya jendela diperbesar, atau lirik di layar penuh baru muncul
        UpdatePadding();
        Scroller.UpdateLayout();
        if (DateTime.UtcNow >= _browseUntil)
            ScrollToActive(animate: false);
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (sender.IsRepeating)
            UpdateActiveLine(force: false);
        else
            UpdateTimer();
    }

    private void UpdateActiveLine(bool force)
    {
        if (_shown is not { IsSynced: true } lyrics)
            return;

        bool browsing = DateTime.UtcNow < _browseUntil;
        int index = lyrics.IndexAt(_playback.Position + HighlightLead);
        bool changed = index != _activeIndex;
        if (changed)
        {
            int previous = _activeIndex;
            _activeIndex = index;
            // Di layar penuh dua baris setelah fokus juga berubah terang. Saat seek, perbarui
            // pula baris yang dilompati karena posisi relatifnya berubah dari depan ke belakang.
            ApplyFocus(Math.Max(0, Math.Min(previous, index)),
                Math.Min(_rows.Count - 1, Math.Max(previous, index) + (FadeByDistance ? 2 : 0)));
        }
        if (!browsing && (changed || force || _recenterPending))
        {
            _recenterPending = false;
            ScrollToActive(animate: true);
        }
    }

    private void ApplyFocus(int first, int last)
    {
        bool synced = _shown is { IsSynced: true };
        bool animate = synced && Animations.Enabled;
        for (int i = first; i <= last; i++)
        {
            var row = _rows[i];
            if (!animate)
            {
                row.OpacityTransition = null;
                row.ScaleTransition = null;
            }
            row.Opacity = OpacityFor(i);
            row.CenterPoint = new Vector3(0, (float)(row.ActualHeight / 2), 0);
            row.Scale = synced && i != _activeIndex ? InactiveScale : Vector3.One;

            // Pasang setelah nilai awal agar seluruh bait tidak berkedip saat pertama muncul.
            if (animate && row.OpacityTransition is null)
            {
                row.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };
                row.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(240) };
            }
        }
    }

    private double OpacityFor(int index)
    {
        if (_shown is not { IsSynced: true })
            return PlainOpacity;
        if (index == _activeIndex)
            return 1;
        if (index == _hoveredIndex)
            return 0.82;
        if (!FadeByDistance)
            return DimOpacity;

        // Sebelum baris pertama (_activeIndex -1), baris pertama dianggap baris berikutnya
        int distance = index - _activeIndex;
        return distance switch
        {
            < 0 => 0.15,
            1 => 0.55,
            2 => 0.4,
            _ => 0.28,
        };
    }

    private void ScrollToActive(bool animate)
    {
        if (_shown is not { IsSynced: true } || _rows.Count == 0)
            return;

        var row = _rows[Math.Max(_activeIndex, 0)];
        double height = Scroller.ViewportHeight;
        double target = Math.Clamp(row.ActualOffset.Y - height * ActiveLinePosition, 0, Scroller.ScrollableHeight);
        double distance = target - Scroller.VerticalOffset;
        // Pindahkan posisi logis sekaligus. Animasi bawaan ChangeView yang belum selesai
        // bisa terus menggeser panel setelah pengguna melompat ke bait lain.
        Scroller.ChangeView(null, target, null, disableAnimation: true);
        if (!animate || !Animations.Enabled || height <= 0)
        {
            StopScrollAnimation();
            return;
        }

        // Hanya teks yang bergerak. Saat seek jauh, hindari menggulir seluruh lagu.
        bool far = Math.Abs(distance) > height;
        float shift = far ? Math.Sign(distance) * (IsFullScreen ? 32 : 16) : (float)distance;
        if (Math.Abs(shift) >= 1)
            Animations.MoveFrom(LinesPanel, 0, shift, far ? 220 : 320);
    }

    private void StopScrollAnimation() =>
        ElementCompositionPreview.GetElementVisual(LinesPanel).StopAnimation("Translation");

    private void StartBrowsing()
    {
        if (_shown is not { IsSynced: true })
            return;
        StopScrollAnimation();
        _browseUntil = DateTime.UtcNow + BrowseHold;
        _recenterPending = true;
        if (!_playback.IsPlaying)
            UpdateTimer();
    }

    private void Row_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int index } || _shown is not { IsSynced: true } lyrics || index >= lyrics.Lines.Count)
            return;

        // Klik baris: lompat ke baris itu dan putar, seperti Apple Music
        _browseUntil = DateTime.MinValue;
        _recenterPending = false;
        _playback.SeekTo(lyrics.Lines[index].Time);
        if (!_playback.IsPlaying)
            _playback.TogglePlayPause();
        UpdateActiveLine(force: true);
    }

    private void RetryButton_Click(object sender, RoutedEventArgs e) => _lyrics.Retry();

    /// <summary>Baris kecil di bawah lirik asli: cara baca, terjemahan, atau baris dwibahasa dari file LRC.</summary>
    private TextBlock SmallLine(string text, Windows.UI.Text.FontWeight weight) => new()
    {
        Text = text,
        FontSize = IsFullScreen ? 28 : Math.Round(LineFontSize * 0.6),
        FontWeight = weight,
        TextWrapping = TextWrapping.Wrap,
    };

    // Kredit penulis lagu di bawah lirik ("Written by: ..."), dibaca dari tag LYRICIST dan COMPOSER lagunya
    private string? _creditsPath;
    private string? _writtenBy;

    private async System.Threading.Tasks.Task LoadCreditsAsync(string path)
    {
        if (_creditsPath == path)
        {
            UpdateFooter(); // baris digambar ulang untuk lagu yang sama: kreditnya sudah ada
            return;
        }
        _creditsPath = path;
        _writtenBy = null;
        string? credits = await System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var tags = TagEditor.Read(path);
                return SongCredits.WrittenBy(tags.Get("lyricist"), tags.Get("composer"), tags.Get("writer"));
            }
            catch (Exception)
            {
                return null; // file tidak bisa dibaca: lirik tetap tampil tanpa kredit
            }
        });
        if (_creditsPath != path)
            return; // lagu sudah berganti selama tag dibaca
        _writtenBy = credits;
        UpdateFooter();
    }

    /// <summary>
    /// Di bawah lirik, seperti Apple Music: penulis lagunya. Sumber lirik (tag, .lrc, LRCLIB) tidak ditampilkan di
    /// sini; keterangannya ada di editor lirik. Selama lirik bertanda waktu dicari di LRCLIB, keterangannya ditambahkan.
    /// </summary>
    private void UpdateFooter()
    {
        if (_footer is null)
            return;
        var lines = new List<string>();
        if (_writtenBy is not null)
            lines.Add(_writtenBy);
        if (_lyrics.IsCheckingOnline)
            lines.Add("Looking for time-synced lyrics on LRCLIB…");
        _footer.Text = string.Join("\n", lines);
        _footer.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
