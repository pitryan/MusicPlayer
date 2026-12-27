using System;
using System.ComponentModel;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using MusicPlayer.Helpers;
using MusicPlayer.Services;
using MusicPlayer.ViewModels;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace MusicPlayer;

/// <summary>
/// Pemutar layar penuh, dibuka dari MiniPlayer. Tombol keluar dan Esc kembali ke MiniPlayer; tombol × menutupnya
/// dan memunculkan jendela utama lagi (keduanya diatur MainWindow). Tombol lirik memindah pemutar ke kiri dan
/// menampilkan lirik di kanan; pilihan itu diingat untuk lain kali.
/// </summary>
public sealed partial class NowPlayingWindow : Window
{
    // CurrentCover milik PlaybackService hanya selebar 116 piksel (cukup untuk LCD dan MiniPlayer), jadi terlihat
    // buram kalau diperbesar ke 600 piksel. Layar penuh memuat cover-nya sendiri dengan ukuran ini.
    private const int LargeCoverPixels = 1280;

    // Lirik di layar penuh menyala atau tidak, diingat seperti di Apple Music
    private const string ShowLyricsSetting = "FullScreenLyrics";

    // Antrean di layar penuh menyala atau tidak, diingat juga
    private const string ShowQueueSetting = "FullScreenQueue";

    // Lirik sedang tampil di kanan (dipertahankan selama lirik lagu berikutnya dicari)
    private readonly PanelTransition _panels = new(32, 0, 280);
    private bool _sideBySide;
    private int _arrangedSpan;
    private int _coverRequest;

    public NowPlayingWindow(WindowId displayOf)
    {
        InitializeComponent();
        // Binding di Grid menghindari langganan otomatis x:Bind ke Window.Activated.
        PlayerRoot.DataContext = Playback;
        Animations.AttachButtonFeedback(LyricsToggle, QueueToggle);
        PlayerArea.SizeChanged += PlayerArea_SizeChanged;
        if (Content is UIElement root)
        {
            PlaybackShortcuts.Attach(root); // Spasi, Ctrl+←/→, Ctrl+↑/↓

            // Tombol back mouse keluar dari layar penuh, sama seperti Esc
            root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
            {
                if (!e.GetCurrentPoint(root).Properties.IsXButton1Pressed)
                    return;
                e.Handled = true;
                App.MainWindow.ShowMiniPlayer();
            }), true);
        }

        // Pindah dulu ke layar asal (tempat MiniPlayer berada), baru dijadikan layar penuh: mode layar penuh
        // selalu memakai layar tempat jendela itu sedang berada, dan jendela baru belum tentu muncul di sana
        var display = DisplayArea.GetFromWindowId(displayOf, DisplayAreaFallback.Nearest);
        AppWindow.MoveAndResize(display.OuterBounds);
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);

        Playback.PropertyChanged += OnPlaybackPropertyChanged;
        App.Lyrics.Changed += OnLyricsChanged;
        Playback.UpNext.CollectionChanged += UpNext_CollectionChanged;
        VisibilityChanged += OnVisibilityChanged;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            Animations.Settings.AnimationsEnabledChanged += OnEffectsChanged;
        Animations.Settings.AdvancedEffectsEnabledChanged += OnEffectsChanged;
        Closed += OnClosed;
        LargeCover.Source = Playback.CurrentCover;
        _ = LoadLargeCoverAsync();

        // Antrean dan lirik bergantian; kalau dua-duanya tersimpan menyala, antrean yang dipakai
        QueueToggle.IsChecked = AppSettings.Get(ShowQueueSetting, false);
        LyricsToggle.IsChecked = QueueToggle.IsChecked != true && AppSettings.Get(ShowLyricsSetting, true);
        UpdateLyricsLayout();
    }

    public PlaybackService Playback { get; } = App.Playback;

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Closed -= OnClosed;
        VisibilityChanged -= OnVisibilityChanged;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            Animations.Settings.AnimationsEnabledChanged -= OnEffectsChanged;
        Animations.Settings.AdvancedEffectsEnabledChanged -= OnEffectsChanged;
        foreach (var layer in new[] { BackdropSwirl1, BackdropSwirl2, BackdropSwirl3 })
            ElementCompositionPreview.GetElementVisual(layer).StopAnimation("RotationAngleInDegrees");
        Array.Clear(_spins);
        _panels.Cancel();
        _coverRequest++;
        PlayerArea.SizeChanged -= PlayerArea_SizeChanged;
        Playback.PropertyChanged -= OnPlaybackPropertyChanged;
        App.Lyrics.Changed -= OnLyricsChanged;
        Playback.UpNext.CollectionChanged -= UpNext_CollectionChanged;
        LyricsArea.IsActive = false;
        PlayerRoot.DataContext = null;
    }

    private void OnPlaybackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackService.CurrentTrack))
            _ = LoadLargeCoverAsync();
        else if (e.PropertyName is nameof(PlaybackService.IsPlaying) or nameof(PlaybackService.CurrentCover))
            UpdateBackdropMotion();
    }

    /// <summary>
    /// Satu lapis latar: ukuran sisinya dan geseran titik putarnya dari tengah (keduanya kali diagonal layar), sudut awal,
    /// arah, dan lama satu putaran. Supaya lapis yang berputar selalu menutupi layar, sisinya minimal diagonal ditambah empat
    /// kali geseran titik putarnya: tengah lapis mengitari titik putar, sedangkan tengah layar juga sejauh geseran itu darinya.
    /// </summary>
    private sealed record Swirl(float Size, Vector2 PivotOffset, float StartDegrees, bool Clockwise, TimeSpan Period);

    private static readonly Swirl[] Swirls =
    [
        new(1.05f, Vector2.Zero, 0, Clockwise: true, TimeSpan.FromSeconds(70)),
        new(1.6f, new Vector2(0.12f, -0.08f), 120, Clockwise: false, TimeSpan.FromSeconds(50)),
        new(1.35f, new Vector2(-0.06f, 0.05f), 240, Clockwise: true, TimeSpan.FromSeconds(90)),
    ];

    private readonly AnimationController?[] _spins = new AnimationController?[Swirls.Length];

    private void OnVisibilityChanged(object sender, WindowVisibilityChangedEventArgs args) => UpdateBackdropMotion();

    private void OnEffectsChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(UpdateBackdropMotion);

    // Jeda pada sudut terakhir. Saat transparansi dimatikan acrylic menutupi seluruh latar.
    private void UpdateBackdropMotion()
    {
        if (_spins[0] is null)
            return; // Belum ditata, atau notifikasi Windows tiba setelah jendela ditutup.

        bool run = Visible && Playback.IsPlaying && Playback.CurrentCover is not null
            && Animations.Enabled && Animations.Settings.AdvancedEffectsEnabled;
        foreach (var spin in _spins)
        {
            if (run)
                spin?.Resume();
            else
                spin?.Pause();
        }
    }

    private void BackdropLayer_SizeChanged(object sender, SizeChangedEventArgs e) => LayOutBackdrop(e.NewSize);

    /// <summary>Lapis-lapis latar mengikuti ukuran layar, lalu berputar (lihat <see cref="Swirls"/>).</summary>
    private void LayOutBackdrop(Size screen)
    {
        float diagonal = (float)Math.Sqrt(screen.Width * screen.Width + screen.Height * screen.Height);
        var center = new Vector2((float)screen.Width, (float)screen.Height) / 2;
        FrameworkElement[] layers = [BackdropSwirl1, BackdropSwirl2, BackdropSwirl3];

        for (int i = 0; i < layers.Length; i++)
        {
            var swirl = Swirls[i];
            float size = swirl.Size * diagonal;
            layers[i].Width = size;
            layers[i].Height = size;
            Canvas.SetLeft(layers[i], center.X - size / 2);
            Canvas.SetTop(layers[i], center.Y - size / 2);
            var pivot = new Vector2(size / 2) + swirl.PivotOffset * diagonal;
            var visual = ElementCompositionPreview.GetElementVisual(layers[i]);
            visual.CenterPoint = new Vector3(pivot, 0);
            _spins[i] ??= Animations.Spin(visual, swirl.StartDegrees, swirl.Clockwise, swirl.Period);
        }
        UpdateBackdropMotion();
    }

    private async Task LoadLargeCoverAsync()
    {
        int request = ++_coverRequest;
        var track = Playback.CurrentTrack;
        var cover = track is null ? null :
            await CoverImageLoader.LoadAsync(track.FilePath, decodePixelWidth: LargeCoverPixels);

        // Termasuk saat berpindah A → B → A atau jendela ditutup sambil memuat.
        if (request == _coverRequest)
            LargeCover.Source = cover;
    }

    private void ExitFullScreen_Click(object sender, RoutedEventArgs e) => App.MainWindow.ShowMiniPlayer();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Escape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        App.MainWindow.ShowMiniPlayer();
    }

    private void LyricsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (LyricsToggle.IsChecked == true)
            QueueToggle.IsChecked = false;
        SaveSidePanel();
        UpdateLyricsLayout();
    }

    private void QueueToggle_Click(object sender, RoutedEventArgs e)
    {
        if (QueueToggle.IsChecked == true)
            LyricsToggle.IsChecked = false;
        SaveSidePanel();
        UpdateLyricsLayout();
    }

    private void SaveSidePanel()
    {
        AppSettings.Set(ShowLyricsSetting, LyricsToggle.IsChecked == true);
        AppSettings.Set(ShowQueueSetting, QueueToggle.IsChecked == true);
    }

    private void OnLyricsChanged(object? sender, EventArgs e) => UpdateLyricsLayout();

    // Geser pusat pemutar mendekati lirik. Sisakan ruang untuk cover pada layar sempit.
    private static double PlayerOffset(double width, int span) =>
        span == 1 ? Math.Clamp((width - 640) / 4, 0, 60) : 0;

    private void PlayerArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        int span = Grid.GetColumnSpan(PlayerArea);
        double offset = PlayerOffset(e.NewSize.Width, span);
        // Kontrol butuh 128 di tengah dan ruang untuk dua tombol di sisi kiri.
        double inset = Math.Clamp((e.NewSize.Width - 296) / 2, 0, 24);
        PlayerArea.Padding = new Thickness(inset + 2 * offset, 0, inset, 0);
        if (_arrangedSpan != 0 && span != _arrangedSpan && e.PreviousSize.Width > 0)
        {
            double previousCenter = e.PreviousSize.Width / 2 + PlayerOffset(e.PreviousSize.Width, _arrangedSpan);
            double center = e.NewSize.Width / 2 + offset;
            Animations.MoveFrom(PlayerArea, (float)(previousCenter - center), 0, 320);
        }
        _arrangedSpan = span;
    }

    /// <summary>
    /// Pemutar di kiri dan lirik di kanan kalau lirik dinyalakan dan lagu ini punya lirik; selain itu pemutar di
    /// tengah. Selama lirik lagu berikutnya dicari, tata letak dibiarkan dulu, supaya tidak berpindah dua kali.
    /// </summary>
    private void UpdateLyricsLayout()
    {
        bool queue = QueueToggle.IsChecked == true;
        bool wanted = LyricsToggle.IsChecked == true && !queue;
        LyricsArea.IsActive = wanted;

        var state = App.Lyrics.State;
        if (!wanted)
            _sideBySide = false;
        else if (state != LyricsState.Loading)
            _sideBySide = state == LyricsState.Ready;

        // Pertahankan posisi cover sampai panel lama selesai keluar.
        FrameworkElement? target = _sideBySide ? LyricsArea : queue ? QueueArea : null;
        _panels.Switch(LyricsArea, QueueArea, target, () =>
        {
            Grid.SetColumnSpan(PlayerArea, target is null ? 2 : 1);
            UpdateQueueEmpty();
        });

        // Lagu tanpa lirik: tombolnya tidak bisa diklik, seperti Apple Music. Pilihannya tetap diingat, jadi lirik
        // muncul lagi begitu lagu berikutnya punya lirik.
        LyricsToggle.IsEnabled = !wanted || state is LyricsState.Ready or LyricsState.Loading;
    }

    private void UpNext_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateQueueEmpty();

    private void UpdateQueueEmpty() =>
        FullQueueEmpty.Visibility = Playback.UpNext.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void FullQueueList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is QueueEntry entry)
            entry.EnsureCover();
    }

    private void FullQueueList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is QueueEntry entry)
            Playback.PlayFromQueue(entry);
    }

    // Go to Album/Artist dan Get Info menutup layar penuh dan membuka halamannya di jendela utama
    private void FullQueueList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is QueueEntry entry)
            TrackMenu.ShowForQueueEntry(FullQueueList, e.GetPosition(FullQueueList), entry);
    }
}
