using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MusicPlayer.Library;
using MusicPlayer.Pages;
using MusicPlayer.Helpers;
using MusicPlayer.Services;
using MusicPlayer.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace MusicPlayer;

public sealed partial class MainWindow : Window
{
    /// <summary>Dipakai oleh x:Bind di MainWindow.xaml.</summary>
    public PlaybackService Playback { get; } = App.Playback;

    // Pencarian dijalankan sebentar setelah pengguna berhenti mengetik, bukan di setiap huruf
    private readonly DispatcherQueueTimer _searchTimer;

    public MainWindow()
    {
        StartupProfile.Mark("WindowConstructor");
        InitializeComponent();
        StartupProfile.Mark("WindowXamlInitialized");
        Animations.AttachVisibilityFade(LcdCoverOverlay, LcdElapsedText, LcdRemainingText, BackButton,
            UpNextList, HistoryList, QueueModes, ClearQueueButton, QueueEmptyText);
        Animations.AttachButtonFeedback(ShuffleToggle, RepeatToggle, LyricsToggle, QueueToggle,
            LcdFavouriteButton, LcdMoreButton, BackButton);
        // Spasi, Ctrl+←/→, Ctrl+↑/↓, dan Ctrl+F untuk pencarian; Alt+←/→ dan tombol back/forward mouse untuk berpindah
        // halaman, seperti browser dan File Explorer
        if (Content is UIElement root)
        {
            PlaybackShortcuts.Attach(root, () => SearchBox.Focus(FocusState.Keyboard));
            AttachNavigationShortcuts(root);
        }

        // Bar atas menyatu dengan title bar, seperti Apple Music
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TopBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = Colors.White;
        AppWindow.Resize(new SizeInt32(1400, 900));

        // Hitung ulang area yang bisa diklik setiap kali ukuran LCD berubah atau skala layar diganti
        LcdBorder.SizeChanged += (_, e) =>
        {
            // Kedua sisi sama lebar supaya judul tetap di tengah saat label disembunyikan.
            bool compact = e.NewSize.Width < 420;
            LcdQuality.SetIconOnly(compact);
            LcdQualityColumn.Width = LcdActionsColumn.Width = new GridLength(compact ? 52 : 88);
            UpdateTitleBarRegions();
        };
        // Sisa waktu sleep timer melebarkan tombol-tombol kanan
        RightButtonsPanel.SizeChanged += (_, _) => UpdateTitleBarRegions();
        TopBar.Loaded += (_, _) =>
        {
            if (Content?.XamlRoot is { } xamlRoot)
                xamlRoot.Changed += (_, _) => UpdateTitleBarRegions();
        };

        // Tombol back hanya muncul kalau ada halaman untuk kembali, misalnya dari detail album ke Albums
        ContentFrame.Navigated += (_, _) => UpdateBackButton();

        // Kotak yang diklik tidak tetap membesar dan tersorot saat halamannya dibuka lagi dengan Back
        ContentFrame.Navigating += (_, _) => Animations.ResetHover();

        // Saat jendela terbuka, fokus jatuh ke kotak pencarian (elemen pertama yang bisa difokus) sehingga garis merahnya
        // langsung menyala. Fokus dipindah ke menu yang terpilih, tanpa tanda fokus keyboard.
        NavView.Loaded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (NavView.SelectedItem is NavigationViewItem selected
                && NavView.ContainerFromMenuItem(selected) is Control container)
                container.Focus(FocusState.Programmatic);
        });

        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(300);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += (_, _) => _ = ShowSearchAsync(SearchBox.Text);

        StartupProfile.Mark("WindowConfigured");
        RefreshFolderItems();

        Playback.UpNext.CollectionChanged += (_, _) => UpdateQueueTexts();
        Playback.PlayRecorded += (_, _) => { if (IsHistoryTabSelected) LoadHistory(); };
        UpdateQueueTexts();

        // Bintang di LCD mengikuti lagu yang sedang diputar, dan perubahan favorit dari mana pun
        Playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaybackService.CurrentTrack))
                UpdateLcdFavourite();
        };
        App.Favourites.Changed += (_, _) => UpdateLcdFavourite();
        UpdateLcdFavourite();

        // Daftar playlist di sidebar mengikuti playlist yang dibuat, diganti nama, atau dihapus
        RefreshPlaylistItems();
        App.Playlists.Changed += (_, _) => RefreshPlaylistItems();

        StartupProfile.Mark("SidebarReady");

        // Halaman pertama: Recently Added
        NavView.SelectedItem = NavView.MenuItems.OfType<NavigationViewItem>().First();
        NavigateToSection("recent");
        StartupProfile.Mark("RecentlyAddedBound");

        // Menutup jendela saat editor punya perubahan yang belum disimpan: ditanya dulu
        AppWindow.Closing += AppWindow_Closing;

        // Tombol Previous/Play/Next di thumbnail taskbar, dan ikon di notification area (lihat TraySettings)
        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _taskbarButtons = new TaskbarButtons(hwnd, Playback);
        _tray = new TrayIcon(hwnd, Playback) { IsVisible = TraySettings.ShowIcon };
        _tray.ShowRequested += (_, _) => BringToFront();
        _tray.ExitRequested += (_, _) => Exit();
        TraySettings.Changed += TraySettings_Changed;
        _windowMessages = new WindowSubclass(hwnd, OnWindowMessage);

        Closed += (_, _) =>
        {
            // Aplikasi ditutup: MiniPlayer atau layar penuh ikut ditutup, supaya tidak ada jendela yang tertinggal
            _isClosing = true;
            _panels.Cancel();
            TraySettings.Changed -= TraySettings_Changed;
            _windowMessages.Dispose();
            _tray.Dispose();
            _taskbarButtons.Dispose();
            _replacement?.Close();
            App.Session.SaveNow(); // posisi terakhir, selagi lagunya masih terbuka
            App.LibraryWatcher.Dispose();
            Playback.Dispose();
        };
    }

    // ── Bar atas ─────────────────────────────────────────────

    private void NavView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Sisakan ruang untuk judul lagu dan kontrol pada jendela laptop.
        NavView.OpenPaneLength = e.NewSize.Width < 1280 ? 232 : (double)Application.Current.Resources["SidebarWidth"];
    }

    private void TopBar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTitleBarRegions();

    /// <summary>
    /// Seluruh bar atas berfungsi sebagai title bar (bisa diseret untuk memindah jendela), kecuali
    /// tombol transport dan LCD yang harus tetap bisa diklik. Area itu ditandai sebagai "passthrough".
    /// </summary>
    private void UpdateTitleBarRegions()
    {
        // Saat jendela di-minimize, ukurannya tidak berarti (bahkan bisa negatif), jadi lewati saja.
        // Perhitungan diulang otomatis saat jendela dibuka kembali.
        if (Content?.XamlRoot is not { IsHostVisible: true } xamlRoot
            || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            return;

        double scale = xamlRoot.RasterizationScale; // misalnya 1.25 kalau skala layar 125%

        // Sisakan ruang untuk tombol minimize/maximize/close milik Windows di kanan
        double captionWidth = AppWindow.TitleBar.RightInset / scale;
        if (double.IsFinite(captionWidth) && captionWidth >= 0)
            CaptionButtonsColumn.Width = new GridLength(captionWidth);

        RectInt32[] interactive =
        [
            ToWindowRect(TransportPanel, scale),
            ToWindowRect(LcdBorder, scale),
            ToWindowRect(RightButtonsPanel, scale),
        ];
        InputNonClientPointerSource
            .GetForWindowId(AppWindow.Id)
            .SetRegionRects(NonClientRegionKind.Passthrough, interactive);
    }

    /// <summary>Posisi elemen di jendela, dalam piksel fisik layar.</summary>
    private static RectInt32 ToWindowRect(FrameworkElement element, double scale)
    {
        Rect bounds = element.TransformToVisual(null)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

        return new RectInt32(
            (int)Math.Round(bounds.X * scale),
            (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(Math.Max(0, bounds.Width) * scale),
            (int)Math.Round(Math.Max(0, bounds.Height) * scale));
    }




    private void ShuffleToggle_Click(object sender, RoutedEventArgs e) =>
        Playback.IsShuffle = ShuffleToggle.IsChecked == true;

    private void RepeatToggle_Click(object sender, RoutedEventArgs e)
    {
        Playback.CycleRepeat();

        // Tombol ini punya tiga keadaan (Off, All, One), jadi status menyalanya diatur sendiri:
        // dari All ke One tombol tetap menyala, walaupun ToggleButton biasanya bergantian nyala-mati.
        RepeatToggle.IsChecked = Playback.IsRepeatOn;
    }

    // ── Panel Playing Next ───────────────────────────────────

    private readonly PanelTransition _panels = new(24, 0, 230);
    private const int HistoryLimit = 100;

    private bool IsHistoryTabSelected => QueueTabs.SelectedItem == HistoryTab;

    private void QueueToggle_Click(object sender, RoutedEventArgs e) =>
        ShowRightPanel(queue: QueueToggle.IsChecked == true, lyrics: false);

    private void LyricsToggle_Click(object sender, RoutedEventArgs e) =>
        ShowRightPanel(queue: false, lyrics: LyricsToggle.IsChecked == true);

    /// <summary>
    /// Panel lirik dan panel Playing Next berbagi tempat di kanan, seperti Apple Music: membuka yang satu menutup yang
    /// lain, dan hanya tombol panel yang terbuka yang menyala.
    /// </summary>
    private void ShowRightPanel(bool queue, bool lyrics)
    {
        QueueToggle.IsChecked = queue;
        LyricsToggle.IsChecked = lyrics;
        _panels.Switch(QueuePanel, LyricsPanel, queue ? QueuePanel : lyrics ? LyricsPanel : null, () =>
        {
            LyricsPanelView.IsActive = lyrics;
            if (queue && IsHistoryTabSelected)
                LoadHistory();
        });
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

    // ── Drag & drop dari Explorer ────────────────────────────

    /// <summary>
    /// Di-drop di atas panel Playing Next (atau sambil menahan Ctrl di mana saja): lagunya ditambahkan ke antrean, bukan
    /// menggantikannya.
    /// </summary>
    private bool AddsToQueue(DragEventArgs e)
    {
        if (e.Modifiers.HasFlag(DragDropModifiers.Control))
            return true;
        if (QueuePanel.Visibility != Visibility.Visible)
            return false;

        Point point = e.GetPosition(QueuePanel);
        return point.X >= 0 && point.Y >= 0 && point.X < QueuePanel.ActualWidth && point.Y < QueuePanel.ActualHeight;
    }

    /// <summary>File atau folder dari Explorer bisa di-drop di mana saja di jendela ini (lihat FileOpener).</summary>
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        // Geseran lain, misalnya mengurutkan Playing Next, tidak membawa file dan diurus kontrolnya sendiri
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = AddsToQueue(e) ? "Add to Playing Next" : "Play";
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        bool addToQueue = AddsToQueue(e);
        IReadOnlyList<IStorageItem> items;
        var deferral = e.GetDeferral();
        try
        {
            items = await e.DataView.GetStorageItemsAsync();
        }
        catch (COMException)
        {
            return; // aplikasi asal file-nya sudah tidak menyediakan datanya
        }
        finally
        {
            deferral.Complete();
        }

        await FileOpener.OpenAsync(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList(), addToQueue);
    }

    // ── MiniPlayer dan layar penuh ───────────────────────────

    // Jendela yang sedang menggantikan jendela utama (MiniPlayer atau layar penuh); paling banyak satu
    private Window? _replacement;
    private bool _isClosing;

    private void LcdCover_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        LcdCoverOverlay.Visibility = Visibility.Visible;
    }

    private void LcdCover_PointerExited(object sender, PointerRoutedEventArgs e) =>
        LcdCoverOverlay.Visibility = Visibility.Collapsed;

    private void LcdCover_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // Jendela ini akan disembunyikan, jadi efek hover-nya dimatikan dulu supaya tidak tertinggal saat muncul lagi
        LcdCoverOverlay.Visibility = Visibility.Collapsed;
        SetLcdTimesVisible(false);
        ShowMiniPlayer();
    }

    /// <summary>Membuka MiniPlayer. Dipakai cover LCD dan tombol keluar di layar penuh.</summary>
    public void ShowMiniPlayer() => ShowInstead(new MiniPlayerWindow());

    /// <summary>Membuka layar penuh di layar tempat MiniPlayer (atau jendela ini) sedang berada.</summary>
    public void ShowFullScreen() => ShowInstead(new NowPlayingWindow((_replacement ?? this).AppWindow.Id));

    /// <summary>
    /// Membuka pengaturan audio di Settings (tombol "Audio Quality Settings" di popup kualitas). Kalau sedang di
    /// MiniPlayer atau layar penuh, jendela itu ditutup dulu, supaya jendela utama muncul lagi.
    /// </summary>
    public void OpenAudioSettings() => _ = OpenAudioSettingsAsync();

    private async Task OpenAudioSettingsAsync()
    {
        // Jendela utama dimunculkan dulu, supaya dialog "Discard changes?" (kalau ada) terlihat
        _replacement?.Close();
        if (await OpenSettingsAsync())
            (ContentFrame.Content as SettingsPage)?.ShowAudioSettings();
    }

    /// <summary>
    /// Settings dibuka dari menu ••• di kepala sidebar (seperti Apple Music), jadi tidak ada menu sidebar yang aktif.
    /// False kalau pengguna memilih tetap di editor.
    /// </summary>
    private async Task<bool> OpenSettingsAsync()
    {
        if (!await ConfirmLeaveAsync())
            return false;

        NavView.SelectedItem = null;
        NavigateToSection("settings");
        return true;
    }

    private void SettingsMenu_Click(object sender, RoutedEventArgs e) => _ = OpenSettingsAsync();

    private void MiniPlayerMenu_Click(object sender, RoutedEventArgs e) => ShowMiniPlayer();

    private void FullScreenMenu_Click(object sender, RoutedEventArgs e) => ShowFullScreen();

    /// <summary>
    /// Jendela lain menggantikan jendela utama: jendela utama disembunyikan, lalu muncul lagi seperti semula begitu
    /// jendela itu ditutup. Kalau jendela pengganti lain sedang terbuka (MiniPlayer ⇄ layar penuh), jendela itu
    /// ditutup tanpa memunculkan jendela utama.
    /// </summary>
    private void ShowInstead(Window window)
    {
        Window? previous = _replacement;
        _replacement = window;
        window.Closed += Replacement_Closed;

        // Jendela pengganti tampil lebih dulu, supaya aplikasi tidak pernah sesaat tanpa jendela yang terlihat
        window.Activate();
        previous?.Close();
        AppWindow.Hide();
    }

    private void Replacement_Closed(object sender, WindowEventArgs args)
    {
        var window = (Window)sender;
        window.Closed -= Replacement_Closed;
        // Kalau ditutup karena berganti pemutar, jendela utama tetap tersembunyi.
        if (!ReferenceEquals(_replacement, window))
            return;

        _replacement = null;
        if (_isClosing)
            return;

        AppWindow.Show();
        Activate();
    }

    /// <summary>
    /// Aplikasi dibuka lagi dari Start atau taskbar selagi sudah berjalan (lihat Program): jendela yang sedang dipakai
    /// dimunculkan di depan, yaitu MiniPlayer atau layar penuh kalau salah satunya sedang menggantikan jendela ini.
    /// </summary>
    public void BringToFront()
    {
        Window window = _replacement ?? this;
        // Tersembunyi di notification area (HideToTray), mungkin sambil di-minimize
        if (!window.AppWindow.IsVisible)
            window.AppWindow.Show();
        if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        window.Activate();
    }

    // ── Taskbar dan notification area ────────────────────────

    private const string TrayNoticeSetting = "TrayNoticeShown";
    private const uint WM_SIZE = 0x0005;
    private const uint WM_ENDSESSION = 0x0016;
    private const nint SIZE_MINIMIZED = 1;

    private readonly TaskbarButtons _taskbarButtons;
    private readonly TrayIcon _tray;
    private readonly WindowSubclass _windowMessages;

    // Exit dari menu ikon di notification area: jendela benar-benar ditutup, bukan disembunyikan
    private bool _exitRequested;

    private void TraySettings_Changed(object? sender, EventArgs e) => _tray.IsVisible = TraySettings.ShowIcon;

    private IntPtr? OnWindowMessage(uint message, IntPtr wParam, IntPtr lParam)
    {
        // Di-minimize: ke notification area kalau pengaturannya aktif. Setelah pesan ini selesai, bukan di dalamnya.
        if (message == WM_SIZE && wParam == SIZE_MINIMIZED && TraySettings.MinimizeToTray && _replacement is null)
            DispatcherQueue.TryEnqueue(HideToTray);

        // Windows dimatikan atau logoff selagi aplikasi tersembunyi: jendelanya tidak pernah ditutup, jadi posisi
        // terakhir disimpan sekarang
        if (message == WM_ENDSESSION && wParam != 0)
            App.Session.SaveNow();

        // Pemutar portabel atau kartu SD dicolok atau dicabut (halaman Device)
        if (message == RemovableDrives.WM_DEVICECHANGE)
            RemovableDrives.OnDeviceChange(wParam);
        return null;
    }

    /// <summary>
    /// Jendela disembunyikan dan lagu tetap diputar; jendela muncul lagi dari ikon di notification area, atau saat
    /// aplikasi dibuka lagi dari Start. Pertama kali, Windows memberi tahu bahwa aplikasinya masih berjalan.
    /// </summary>
    private void HideToTray()
    {
        AppWindow.Hide();
        if (!AppSettings.Get(TrayNoticeSetting, false))
        {
            AppSettings.Set(TrayNoticeSetting, true);
            _tray.ShowNotice("MusicPlayer is still running",
                "Your music keeps playing. Click the icon to open MusicPlayer, or right-click it to exit.");
        }
    }

    /// <summary>Exit di menu ikon notification area. Editor dengan perubahan yang belum disimpan tetap ditanya dulu.</summary>
    private void Exit()
    {
        _exitRequested = true;
        if (_replacement is null && PendingEditor is not null)
        {
            _ = ConfirmCloseAsync();
            return;
        }
        _closeConfirmed = true;
        Close();
    }

    /// <summary>
    /// Membuka halaman di dalam menu yang sedang aktif; tombol back kembali ke halaman sebelumnya. Kalau MiniPlayer
    /// atau layar penuh sedang menggantikan jendela utama (misalnya Go to Album dari antrean di MiniPlayer), jendela
    /// itu ditutup dulu supaya halamannya terlihat. Editor dengan perubahan yang belum disimpan ditanya dulu.
    /// </summary>
    public void ShowPage(Type page, object? parameter) => _ = ShowPageAsync(page, parameter);

    private async Task ShowPageAsync(Type page, object? parameter)
    {
        _replacement?.Close();
        if (await ConfirmLeaveAsync())
            ContentFrame.Navigate(page, parameter, Animations.DrillIn);
    }

    private void LcdBorder_RightTapped(object sender, RightTappedRoutedEventArgs e) =>
        ShowLcdMenu(LcdBorder, e.GetPosition(LcdBorder));

    private void LcdMore_Click(object sender, RoutedEventArgs e) =>
        ShowLcdMenu(LcdMoreButton, new Point(0, LcdMoreButton.ActualHeight));

    /// <summary>Menu LCD (klik kanan atau tombol •••): Add to Playlist, Favourite, Go to Album, Go to Artist, Show in File Explorer.</summary>
    private void ShowLcdMenu(UIElement target, Point position)
    {
        if (Playback.CurrentTrack is not { } track)
            return;

        var menu = new MenuFlyout();
        TrackMenu.AddPlaylistItem(menu, [track]);
        TrackMenu.AddFavouriteItem(menu, track);
        TrackMenu.AddGoToItems(menu, track);
        TrackMenu.AddInfoItem(menu, [track]);
        menu.ShowAt(target, position);
    }

    private void LcdFavourite_Click(object sender, RoutedEventArgs e)
    {
        if (Playback.CurrentTrack is { } track)
        {
            App.Favourites.Toggle(track);
            Animations.Pop(App.Favourites.IsFavourite(track) ? LcdStarFilled : LcdStarOutline);
        }
    }

    private void UpdateLcdFavourite()
    {
        bool favourite = App.Favourites.IsFavourite(Playback.CurrentTrack);
        LcdStarOutline.Visibility = favourite ? Visibility.Collapsed : Visibility.Visible;
        LcdStarFilled.Visibility = favourite ? Visibility.Visible : Visibility.Collapsed;
        string label = favourite ? "Remove from Favourites" : "Favourite";
        ToolTipService.SetToolTip(LcdFavouriteButton, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LcdFavouriteButton, label);
    }

    // Waktu berjalan dan sisa waktu hanya tampil saat kursor di atas LCD, supaya LCD tetap lega seperti Apple Music
    private void LcdBorder_PointerEntered(object sender, PointerRoutedEventArgs e) => SetLcdTimesVisible(true);

    private void LcdBorder_PointerExited(object sender, PointerRoutedEventArgs e) => SetLcdTimesVisible(false);

    private void SetLcdTimesVisible(bool visible)
    {
        var visibility = visible && Playback.CurrentTrack is not null ? Visibility.Visible : Visibility.Collapsed;
        LcdElapsedText.Visibility = visibility;
        LcdRemainingText.Visibility = visibility;
    }

    // ── Navigasi ─────────────────────────────────────────────

    private string _currentSection = "";
    private readonly List<object> _folderMenuItems = [];
    private readonly List<object> _playlistMenuItems = [];

    private const string FolderTagPrefix = "folder:";
    private const string PlaylistTagPrefix = "playlist:";
    private const string NewPlaylistTag = "newplaylist";
    private const string NewSmartPlaylistTag = "newsmartplaylist";

    /// <summary>Tag sidebar untuk All Playlists, misalnya untuk kembali ke sana setelah playlist dihapus.</summary>
    public const string AllPlaylistsTag = "playlists";

    /// <summary>
    /// Membuat ulang daftar playlist di sidebar, tepat di bawah Favourite Songs, diakhiri "New Playlist".
    /// Dipanggil saat aplikasi dibuka dan setiap kali playlist dibuat, diganti nama, atau dihapus.
    /// </summary>
    private void RefreshPlaylistItems()
    {
        foreach (object item in _playlistMenuItems)
            NavView.MenuItems.Remove(item);
        _playlistMenuItems.Clear();

        foreach (var playlist in App.Playlists.GetAll())
        {
            _playlistMenuItems.Add(new NavigationViewItem
            {
                Content = playlist.Name,
                Tag = PlaylistTagPrefix + playlist.Id,
                Icon = new FontIcon { Glyph = playlist.IsSmart ? SmartPlaylistGlyph : "\uE8D6" },
            });
        }

        // "New Playlist" membuka dialog nama, bukan halaman, jadi tidak ikut terpilih saat diklik
        _playlistMenuItems.Add(new NavigationViewItem
        {
            Content = "New Playlist",
            Tag = NewPlaylistTag,
            Icon = new FontIcon { Glyph = "\uE710" },
            SelectsOnInvoked = false,
        });
        _playlistMenuItems.Add(new NavigationViewItem
        {
            Content = "New Smart Playlist",
            Tag = NewSmartPlaylistTag,
            Icon = new FontIcon { Glyph = SmartPlaylistGlyph },
            SelectsOnInvoked = false,
        });

        int index = NavView.MenuItems.IndexOf(FindNavItem("favourites")!) + 1;
        foreach (object item in _playlistMenuItems)
            NavView.MenuItems.Insert(index++, item);

        // Playlist yang sedang terbuka tetap terpilih walaupun item sidebar-nya baru dibuat ulang
        if (_currentSection.StartsWith(PlaylistTagPrefix, StringComparison.Ordinal) && FindNavItem(_currentSection) is { } current)
            NavView.SelectedItem = current;
    }

    private NavigationViewItem? FindNavItem(string tag) =>
        NavView.MenuItems.Concat(ToolsItem.MenuItems).OfType<NavigationViewItem>()
            .FirstOrDefault(i => i.Tag as string == tag);

    /// <summary>Pindah ke salah satu menu sidebar dari kode, dan menandainya terpilih.</summary>
    public void ShowSection(string tag)
    {
        if (FindNavItem(tag) is { } item)
        {
            if (ToolsItem.MenuItems.Contains(item))
                ToolsItem.IsExpanded = true;
            NavView.SelectedItem = item;
        }
        NavigateToSection(tag);
    }

    public void ShowPlaylist(long id) => ShowSection(PlaylistTagPrefix + id);

    /// <summary>Ikon smart playlist (petir: isinya berubah sendiri), di sidebar dan halaman playlist.</summary>
    public const string SmartPlaylistGlyph = "";

    private async System.Threading.Tasks.Task CreatePlaylistAsync()
    {
        if (await Dialogs.AskNameAsync("New Playlist", "Create") is { } name)
            ShowPlaylist(App.Playlists.Create(name));
    }

    /// <summary>
    /// Membuat ulang grup "Folders" di sidebar dari daftar folder di Settings.
    /// Dipanggil saat aplikasi dibuka dan setiap kali folder ditambah atau dihapus.
    /// </summary>
    public void RefreshFolderItems()
    {
        foreach (object item in _folderMenuItems)
            NavView.MenuItems.Remove(item);
        _folderMenuItems.Clear();

        var folders = App.Database.GetFolders();
        if (folders.Count == 0)
            return;

        _folderMenuItems.Add(new NavigationViewItemHeader { Content = "Folders" });
        foreach (string folder in folders)
        {
            var item = new NavigationViewItem
            {
                Content = LibraryPaths.DisplayName(folder),
                Tag = FolderTagPrefix + folder,
                Icon = new FontIcon { Glyph = "\uE8B7" },
            };
            ToolTipService.SetToolTip(item, folder); // path lengkap saat kursor diarahkan
            _folderMenuItems.Add(item);
        }

        int index = NavView.MenuItems.IndexOf(ToolsSeparator);
        foreach (object item in _folderMenuItems)
            NavView.MenuItems.Insert(index++, item);
    }

    /// <summary>
    /// Dipanggil setiap kali menu sidebar diklik, termasuk menu yang sedang terpilih.
    /// (SelectionChanged tidak terpanggil untuk menu yang sudah terpilih; itu penyebab menu Albums
    /// tidak merespons saat sedang membuka detail album.)
    /// </summary>
    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == ToolsItem)
            return;

        string tag = args.IsSettingsInvoked
            ? "settings"
            : args.InvokedItemContainer?.Tag as string ?? "songs";

        // Tag dibaca sekarang; dialog "Discard changes?" (kalau ada) ditunggu di luar event ini
        _ = OpenNavItemAsync(tag);
    }

    private async Task OpenNavItemAsync(string tag)
    {
        if (!await ConfirmLeaveAsync())
        {
            // Tetap di editor: sorotan sidebar sudah pindah ke menu yang diklik, jadi dikembalikan ke menu editor itu
            NavView.SelectedItem = FindNavItem(_currentSection);
            return;
        }

        if (tag == NewPlaylistTag)
        {
            // Ditanya sebelum dialog nama, karena playlist baru langsung dibuka setelah dibuat
            await CreatePlaylistAsync();
            return;
        }

        if (tag == NewSmartPlaylistTag)
        {
            await SmartPlaylistDialog.CreateAsync();
            return;
        }

        if (tag == _currentSection)
        {
            // Menu yang sama diklik lagi, misalnya Albums saat membuka detail album:
            // kembali ke halaman utama menu itu, dengan posisi scroll yang sama seperti tadi
            while (ContentFrame.CanGoBack)
                ContentFrame.GoBack();
            return;
        }

        NavigateToSection(tag);
    }

    private void NavigateToSection(string tag)
    {
        _currentSection = tag;

        switch (tag)
        {
            case "recent":
                ContentFrame.Navigate(typeof(AlbumsPage), "recent");
                break;
            case "albums":
                ContentFrame.Navigate(typeof(AlbumsPage), "albums");
                break;
            case "artists":
                ContentFrame.Navigate(typeof(ArtistsPage));
                break;
            case "genres":
                ContentFrame.Navigate(typeof(GenresPage));
                break;
            case "favourites":
                ContentFrame.Navigate(typeof(PlaylistPage), PlaylistPage.Favourites);
                break;
            case AlbumsPage.RecentlyPlayedMode:
                ContentFrame.Navigate(typeof(AlbumsPage), AlbumsPage.RecentlyPlayedMode);
                break;
            case "mostplayed":
                ContentFrame.Navigate(typeof(MostPlayedPage));
                break;
            case "wrapped":
                ContentFrame.Navigate(typeof(WrappedPage));
                break;
            case "quality":
                ContentFrame.Navigate(typeof(QualityPage));
                break;
            case "health":
                ContentFrame.Navigate(typeof(LibraryHealthPage));
                break;
            case "organize":
                ContentFrame.Navigate(typeof(OrganizePage));
                break;
            case "device":
                ContentFrame.Navigate(typeof(DevicePage));
                break;
            case AllPlaylistsTag:
                ContentFrame.Navigate(typeof(AllPlaylistsPage));
                break;
            case not null when tag.StartsWith(PlaylistTagPrefix, StringComparison.Ordinal)
                               && long.TryParse(tag[PlaylistTagPrefix.Length..], out long playlistId):
                ContentFrame.Navigate(typeof(PlaylistPage), playlistId);
                break;
            case not null when tag.StartsWith(FolderTagPrefix, StringComparison.Ordinal):
                ContentFrame.Navigate(typeof(FolderPage), tag[FolderTagPrefix.Length..]);
                break;
            case "settings":
                ContentFrame.Navigate(typeof(SettingsPage));
                break;
            default:
                ContentFrame.Navigate(typeof(SongsPage));
                break;
        }

        // Pindah lewat sidebar memulai "riwayat" baru, jadi tombol back tidak lompat antar menu
        ClearHistory();
    }

    // ── Pencarian ────────────────────────────────────────────

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // Hanya bereaksi pada ketikan pengguna, bukan perubahan teks dari kode
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            return;

        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _searchTimer.Stop();
        _ = ShowSearchAsync(args.QueryText);
    }

    private async Task ShowSearchAsync(string text)
    {
        string query = text.Trim();
        if (query.Length == 0)
            return;

        // Halaman hasil sudah terbuka: cukup perbarui isinya
        if (ContentFrame.Content is SearchPage searchPage)
        {
            searchPage.ShowResults(query);
            return;
        }

        // Mengetik di kotak pencarian saat mengedit: perubahan editor tidak dibuang tanpa ditanya
        if (!await ConfirmLeaveAsync())
            return;

        _currentSection = "search";
        NavView.SelectedItem = null; // tidak ada menu sidebar yang aktif saat melihat hasil pencarian
        ContentFrame.Navigate(typeof(SearchPage), query);
        ClearHistory();
    }

    // ── Back dan forward ─────────────────────────────────────

    private void ClearHistory()
    {
        ContentFrame.BackStack.Clear();
        ContentFrame.ForwardStack.Clear();
        UpdateBackButton();
    }

    private void UpdateBackButton() =>
        BackButton.Visibility = ContentFrame.CanGoBack ? Visibility.Visible : Visibility.Collapsed;

    private void BackButton_Click(object sender, RoutedEventArgs e) => GoBack();

    // Tombol, shortcut, dan tombol mouse tidak menunggu hasilnya; dialog "Discard changes?" (kalau ada) ditunggu di dalam
    private void GoBack() => _ = GoBackAsync();

    private void GoForward() => _ = GoForwardAsync();

    private async Task GoBackAsync()
    {
        if (ContentFrame.CanGoBack && await ConfirmLeaveAsync())
            ContentFrame.GoBack();
    }

    private async Task GoForwardAsync()
    {
        if (ContentFrame.CanGoForward && await ConfirmLeaveAsync())
            ContentFrame.GoForward();
    }

    /// <summary>
    /// Alt+← dan Alt+→, tombol Back/Forward di keyboard, dan tombol samping mouse (tombol 4 dan 5, biasanya di dekat ibu
    /// jari) untuk kembali dan maju, seperti browser dan File Explorer.
    /// </summary>
    private void AttachNavigationShortcuts(UIElement root)
    {
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        AddAccelerator(VirtualKey.Left, VirtualKeyModifiers.Menu, GoBack);
        AddAccelerator(VirtualKey.Right, VirtualKeyModifiers.Menu, GoForward);
        AddAccelerator(VirtualKey.GoBack, VirtualKeyModifiers.None, GoBack);
        AddAccelerator(VirtualKey.GoForward, VirtualKeyModifiers.None, GoForward);

        // handledEventsToo: tombol mouse tetap terbaca walaupun kursor di atas daftar atau tombol yang menangani kliknya
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var properties = e.GetCurrentPoint(root).Properties;
            if (properties.IsXButton1Pressed)
                GoBack();
            else if (properties.IsXButton2Pressed)
                GoForward();
            else
                return;
            e.Handled = true;
        }), true);

        void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                action();
            };
            root.KeyboardAccelerators.Add(accelerator);
        }
    }

    // ── Perubahan yang belum disimpan ────────────────────────

    // Dialog "Discard changes?" atau "Still saving" sedang tampil: permintaan pindah berikutnya (misalnya tombol back
    // mouse ditekan dua kali) ditolak, supaya tidak muncul dua dialog
    private bool _confirmingLeave;
    // Pengguna sudah memilih Discard saat menutup jendela: penutupan berikutnya tidak ditanya lagi
    private bool _closeConfirmed;

    /// <summary>Halaman yang terbuka editor yang masih menyimpan, atau yang punya perubahan belum disimpan.</summary>
    private IUnsavedChanges? PendingEditor =>
        ContentFrame.Content is IUnsavedChanges editor && (editor.IsSaving || editor.HasUnsavedChanges) ? editor : null;

    /// <summary>
    /// Dipanggil sebelum meninggalkan halaman yang sedang terbuka. Kalau halaman itu editor dengan perubahan yang belum
    /// disimpan (IUnsavedChanges), pengguna ditanya dulu; kalau editor itu masih menyimpan, pengguna diminta menunggu.
    /// True kalau boleh pergi.
    /// </summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (PendingEditor is not { } editor)
            return true;
        if (_confirmingLeave || Content?.XamlRoot is not { } xamlRoot)
            return false;
        // WinUI hanya bisa menampilkan satu ContentDialog sekaligus, misalnya saat Paste Lyrics masih terbuka
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).Any(p => p.Child is ContentDialog))
            return false;

        var dialog = editor.IsSaving ? CreateStillSavingDialog(xamlRoot) : new ContentDialog
        {
            Title = "Discard changes?",
            Content = new TextBlock { Text = "Your changes haven't been saved.", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Discard",
            CloseButtonText = "Keep Editing",
            // Enter tidak langsung membuang perubahan
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot,
        };

        _confirmingLeave = true;
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            _confirmingLeave = false;
        }
    }

    /// <summary>
    /// Editor masih menyimpan: belum boleh pergi, karena pesan "Couldn't save" hanya tampil di halaman editor itu, dan
    /// jendela yang ditutup menghentikan aplikasi di tengah penulisan file. Hanya ada tombol OK, jadi selalu tetap di sini.
    /// </summary>
    private static ContentDialog CreateStillSavingDialog(XamlRoot xamlRoot) => new()
    {
        Title = "Still saving",
        Content = new TextBlock { Text = "Wait until your changes are saved.", TextWrapping = TextWrapping.Wrap },
        CloseButtonText = "OK",
        DefaultButton = ContentDialogButton.Close,
        XamlRoot = xamlRoot,
    };

    /// <summary>
    /// Tombol tutup (atau Alt+F4) saat editor punya perubahan yang belum disimpan: penutupan dibatalkan dulu, lalu
    /// jendela ditutup sungguhan kalau pengguna memilih Discard. Saat editor masih menyimpan, penutupan dibatalkan dan
    /// pengguna diminta menunggu.
    /// </summary>
    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        // Selama MiniPlayer atau layar penuh menggantikan jendela ini, jendela ini tersembunyi dan dialognya tidak
        // akan terlihat, jadi ditutup seperti biasa
        if (_closeConfirmed || _replacement is not null)
            return;

        // Tombol tutup menyembunyikan jendela ke notification area; lagu tetap diputar. Perubahan di editor ikut
        // tersimpan di jendela yang tersembunyi itu, jadi tidak perlu ditanya sekarang.
        if (!_exitRequested && TraySettings.CloseToTray)
        {
            args.Cancel = true;
            HideToTray();
            return;
        }

        if (PendingEditor is null)
            return;

        args.Cancel = true;
        _ = ConfirmCloseAsync();
    }

    private async Task ConfirmCloseAsync()
    {
        // Ditutup dari taskbar saat di-minimize atau di belakang jendela lain, atau lewat Exit selagi tersembunyi di
        // notification area: dimunculkan dulu supaya dialognya terlihat
        if (!AppWindow.IsVisible)
            AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();

        // "Still saving" hanya punya OK: kalau penyimpanannya selesai selama dialog terbuka, tidak ada lagi yang
        // ditunggu, jadi jendela langsung ditutup tanpa menekan X lagi. Keep Editing atau gagal menyimpan tetap di sini.
        if (!await ConfirmLeaveAsync()
            && (PendingEditor is not null || ContentFrame.Content is IUnsavedChanges { HasUnseenFailures: true }))
        {
            _exitRequested = false; // tombol tutup berikutnya kembali menyembunyikan jendela
            return;
        }

        _closeConfirmed = true;
        Close();
    }
}
