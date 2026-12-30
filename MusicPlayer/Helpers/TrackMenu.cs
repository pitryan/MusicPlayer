using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Library;
using MusicPlayer.Pages;
using MusicPlayer.ViewModels;
using Windows.Foundation;

namespace MusicPlayer.Helpers;

/// <summary>Menu klik kanan untuk lagu, dipakai bersama oleh semua halaman yang menampilkan daftar lagu.</summary>
public static class TrackMenu
{
    /// <summary>
    /// Menampilkan menu di posisi kursor. "Play" memakai seluruh daftar sebagai antrean,
    /// sama seperti klik dua kali. Halaman album menyembunyikan "Go to Album", dan halaman artis
    /// menyembunyikan "Go to Artist", karena kamu sudah berada di sana. Halaman playlist mengisi
    /// <paramref name="removeFromPlaylist"/> untuk menambahkan "Remove from Playlist".
    /// </summary>
    public static void Show(UIElement target, Point position, IReadOnlyList<Track> list, int index,
        bool goToAlbum = true, bool goToArtist = true, Action? removeFromPlaylist = null)
    {
        if (index < 0 || index >= list.Count)
            return;

        var menu = CreateForTrack(list, index, goToAlbum, goToArtist, removeFromPlaylist);
        menu.ShowAt(target, position);
    }

    internal static MenuFlyout CreateForTrack(IReadOnlyList<Track> list, int index,
        bool goToAlbum = true, bool goToArtist = true, Action? removeFromPlaylist = null)
    {
        var track = list[index];
        var menu = new MenuFlyout();
        menu.Items.Add(CreateItem("Play", "\uE768", () => App.Playback.PlayQueue(list, index)));
        menu.Items.Add(CreateItem("Play Next", "\uE893", () => App.Playback.PlayNext(track)));
        menu.Items.Add(CreateItem("Add to Queue", "\uE710", () => App.Playback.AddToQueue(track)));
        AddPlaylistItem(menu, [track]);
        if (removeFromPlaylist is not null)
            menu.Items.Add(CreateItem("Remove from Playlist", "\uE711", removeFromPlaylist));
        AddFavouriteItem(menu, track);
        AddGoToItems(menu, track, goToAlbum, goToArtist);
        AddInfoItem(menu, [track]);
        AddArtworkItem(menu, [track]);
        // Lirik, cara baca, dan terjemahan, ditulis manual
        menu.Items.Add(CreateItem("Edit Lyrics…", "\uE70F", () => App.MainWindow.ShowPage(typeof(LyricsEditorPage), track)));
        return menu;
    }

    /// <summary>
    /// Menu lagu di antrean Playing Next (jendela utama dan MiniPlayer): Play Now, Remove from Queue, lalu menu lagu
    /// yang biasa.
    /// </summary>
    public static void ShowForQueueEntry(UIElement target, Point position, QueueEntry entry)
    {
        var playback = App.Playback;
        var menu = new MenuFlyout();
        menu.Items.Add(CreateItem("Play Now", "\uE768", () => playback.PlayFromQueue(entry)));
        menu.Items.Add(CreateItem("Remove from Queue", "\uE711", () => playback.RemoveFromQueue(entry)));
        AddPlaylistItem(menu, [entry.Track]);
        AddFavouriteItem(menu, entry.Track);
        AddGoToItems(menu, entry.Track);
        AddInfoItem(menu, [entry.Track]);
        menu.ShowAt(target, position);
    }

    /// <summary>
    /// "Get Info…" untuk satu lagu, atau "Get Album Info…" untuk semua lagu satu album: membuka editor tag.
    /// Dipakai juga oleh menu LCD, panel antrean, History, dan header album. Menu album di luar halaman album memberi
    /// <paramref name="fromAlbumPage"/> false: setelah disimpan, editornya kembali ke halaman asal, bukan pindah ke
    /// halaman album.
    /// </summary>
    public static void AddInfoItem(MenuFlyout menu, IReadOnlyList<Track> tracks, bool album = false, bool fromAlbumPage = true)
    {
        var request = new TagEditorRequest(tracks.Select(t => t.FilePath).ToList(), album ? "Album Info" : "Song Info",
            FromAlbum: album && fromAlbumPage);
        menu.Items.Add(CreateItem(album ? "Get Album Info…" : "Get Info…", "\uE946",
            () => App.MainWindow.ShowPage(typeof(TagEditorPage), request)));
    }

    /// <summary>
    /// "Change Artwork…": ganti cover saja, dari file atau Cover Art Archive (MusicBrainz), tanpa mengubah informasi
    /// lagunya. Untuk satu lagu atau satu album.
    /// </summary>
    public static void AddArtworkItem(MenuFlyout menu, IReadOnlyList<Track> tracks, bool album = false)
    {
        var request = new ArtworkRequest(tracks, album);
        menu.Items.Add(CreateItem("Change Artwork…", "\uE91B", () => App.MainWindow.ShowPage(typeof(ArtworkPage), request)));
    }

    /// <summary>
    /// Submenu "Add to Playlist": New Playlist…, lalu semua playlist. Dipakai untuk satu lagu, satu album, LCD,
    /// antrean, dan History. <paramref name="suggestedName"/> mengisi nama awal playlist baru (misalnya nama album).
    /// </summary>
    public static void AddPlaylistItem(MenuFlyout menu, IReadOnlyList<Track> tracks, string suggestedName = "")
    {
        var submenu = new MenuFlyoutSubItem { Text = "Add to Playlist", Icon = new FontIcon { Glyph = "\uE8D6" } };
        submenu.Items.Add(CreateItem("New Playlist…", "\uE710", () => _ = CreatePlaylistAsync(tracks, suggestedName)));

        // Smart playlist tidak ikut: isinya ditentukan aturannya
        var playlists = App.Playlists.GetHeaders(regularOnly: true);
        if (playlists.Count > 0)
            submenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var playlist in playlists)
            submenu.Items.Add(CreateItem(playlist.Name, "\uE8D6", () => _ = AddToPlaylistAsync(playlist, tracks)));

        menu.Items.Add(submenu);
    }

    /// <summary>Lagu yang sudah ada di playlist itu ditanyakan dulu: tetap ditambahkan, atau dilewati.</summary>
    public static async Task AddToPlaylistAsync(PlaylistHeader playlist, IReadOnlyList<Track> tracks)
    {
        if (!await PlaylistFiles.EnsureInLibraryAsync(tracks))
            return;

        int existing = App.Playlists.CountExisting(playlist.Id, tracks);
        if (existing > 0)
        {
            App.MainWindow.ShowForDialog();
            if (Dialogs.IsAnyOpen)
                return;
        }
        bool skipExisting = existing > 0 && !await Dialogs.AskAddDuplicatesAsync(existing, tracks.Count, playlist.Name);
        if (App.Playlists.Add(playlist.Id, tracks, skipExisting) is null)
            await PlaylistFiles.ShowNotSavedAsync();
    }

    internal static async Task<long?> CreatePlaylistAsync(IReadOnlyList<Track> tracks, string suggestedName,
        string title = "New Playlist", string action = "Create")
    {
        if (!await PlaylistFiles.EnsureInLibraryAsync(tracks))
            return null;
        App.MainWindow.ShowForDialog();
        if (Dialogs.IsAnyOpen || await Dialogs.AskNameAsync(title, action, suggestedName) is not { } name)
            return null;
        var id = App.Playlists.CreateWith(name, tracks);
        if (id is null)
            await PlaylistFiles.ShowNotSavedAsync();
        return id;
    }

    internal static async Task<bool> SetFavouriteAsync(Track track, bool favourite)
    {
        if (favourite && !await PlaylistFiles.EnsureInLibraryAsync(new[] { track }))
            return false;
        if (App.Favourites.Set(track, favourite))
            return true;
        await PlaylistFiles.ShowNotSavedAsync();
        return false;
    }

    /// <summary>
    /// "Favourite" atau "Remove from Favourites", tergantung status lagu itu sekarang. Dipakai juga oleh menu LCD,
    /// panel antrean, dan History.
    /// </summary>
    public static void AddFavouriteItem(MenuFlyout menu, Track track)
    {
        bool favourite = App.Favourites.IsFavourite(track);
        menu.Items.Add(CreateItem(
            favourite ? "Remove from Favourites" : "Favourite",
            favourite ? "\uE735" : "\uE734",
            () => _ = SetFavouriteAsync(track, !favourite)));
    }

    /// <summary>
    /// Menu untuk satu album (tombol ••• di header halaman album, dan di blok album halaman Artists): Play Next, Add to
    /// Queue, Add to Playlist, Go to Artist, Show in File Explorer, Get Album Info, dan Change Artwork.
    /// Di luar halaman album, <paramref name="fromAlbumPage"/> false (lihat <see cref="AddInfoItem"/>).
    /// </summary>
    public static void ShowForAlbum(UIElement target, Point position, IReadOnlyList<Track> tracks, bool fromAlbumPage = true)
    {
        if (tracks.Count == 0)
            return;

        var menu = new MenuFlyout();
        AddQueueItems(menu, tracks);
        AddPlaylistItem(menu, tracks, tracks[0].DisplayAlbum);
        AddGoToItems(menu, tracks[0], goToAlbum: false);
        AddInfoItem(menu, tracks, album: true, fromAlbumPage: fromAlbumPage);
        AddArtworkItem(menu, tracks, album: true);
        menu.ShowAt(target, position);
    }

    /// <summary>
    /// Menu untuk satu artis (tombol ••• di halaman Artists dan halaman artis), untuk semua lagunya sekaligus.
    /// Tanpa Change Artwork: lagu artis tersebar di banyak album, jadi satu cover tidak boleh ditanam ke semuanya.
    /// Halaman artis menyembunyikan "Go to Artist", karena kamu sudah berada di sana.
    /// </summary>
    public static void ShowForArtist(UIElement target, Point position, IReadOnlyList<Track> tracks, string artist,
        bool goToArtist = true)
    {
        if (tracks.Count == 0)
            return;

        var menu = new MenuFlyout();
        AddQueueItems(menu, tracks);
        AddPlaylistItem(menu, tracks, artist);
        AddGoToItems(menu, tracks[0], goToAlbum: false, goToArtist: goToArtist);

        // Diedit sebagai banyak lagu, bukan album (FromAlbum false): setelah disimpan kembali ke halaman artis (dengan
        // nama barunya kalau diubah), bukan pindah ke album lagu pertamanya; tanpa Artwork dan MusicBrainz
        var request = new TagEditorRequest(tracks.Select(t => t.FilePath).ToList(), "Artist Info", Artist: artist);
        menu.Items.Add(CreateItem("Get Artist Info…", "\uE946", () => App.MainWindow.ShowPage(typeof(TagEditorPage), request)));
        menu.ShowAt(target, position);
    }

    /// <summary>Play Next dan Add to Queue untuk banyak lagu sekaligus (satu album atau satu artis).</summary>
    private static void AddQueueItems(MenuFlyout menu, IReadOnlyList<Track> tracks)
    {
        // Play Next dari lagu terakhir ke pertama: setiap lagu masuk ke depan antrean, jadi urutan album tetap terjaga
        menu.Items.Add(CreateItem("Play Next", "\uE893", () =>
        {
            for (int i = tracks.Count - 1; i >= 0; i--)
                App.Playback.PlayNext(tracks[i]);
        }));
        menu.Items.Add(CreateItem("Add to Queue", "\uE710", () =>
        {
            foreach (var track in tracks)
                App.Playback.AddToQueue(track);
        }));
    }

    /// <summary>
    /// Menambahkan "Go to Album", "Go to Artist", dan "Show in File Explorer" ke sebuah menu.
    /// Dipakai juga oleh menu di panel antrean, History, dan LCD.
    /// </summary>
    public static void AddGoToItems(MenuFlyout menu, Track track, bool goToAlbum = true, bool goToArtist = true)
    {
        menu.Items.Add(new MenuFlyoutSeparator());

        if (goToAlbum && App.Database.FindAlbum(track) is { } album)
            menu.Items.Add(CreateItem("Go to Album", "\uE93C", () => App.MainWindow.ShowPage(typeof(AlbumDetailPage), album)));

        // Halaman artis utama, dengan aturan yang sama seperti halaman Artists (tanpa bagian "feat.")
        string artist = ArtistNames.Primary(track.AlbumArtist ?? track.Artist);
        if (goToArtist && artist.Length > 0)
            menu.Items.Add(CreateItem("Go to Artist", "\uE77B", () => App.MainWindow.ShowPage(typeof(ArtistPage), artist)));

        menu.Items.Add(CreateItem("Show in File Explorer", "\uE838", () => ShowInExplorer(track.FilePath)));
    }

    public static MenuFlyoutItem CreateItem(string text, string glyph, Action onClick)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => onClick();
        return item;
    }

    /// <summary>Membuka File Explorer dengan file lagu itu langsung terpilih.</summary>
    private static void ShowInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception)
        {
            // File Explorer gagal dibuka: tidak ada yang bisa dilakukan, aplikasi tetap jalan
        }
    }
}
