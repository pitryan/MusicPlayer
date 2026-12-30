using System;
using System.Collections.Generic;
using System.Linq;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

/// <summary>
/// Playlist buatan sendiri, dipakai bersama lewat <see cref="App.Playlists"/>. Semua perubahan lewat sini, supaya
/// sidebar, All Playlists, dan halaman playlist yang terbuka ikut diperbarui lewat <see cref="Changed"/>.
/// </summary>
public sealed class PlaylistsService
{
    private readonly LibraryDatabase _database;

    public PlaylistsService(LibraryDatabase database) => _database = database;

    /// <summary>Dipicu setiap kali playlist dibuat, diganti nama, dihapus, atau isinya berubah.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<PlaylistSummary> GetAll() => _database.GetPlaylists();

    public IReadOnlyList<PlaylistHeader> GetHeaders(bool regularOnly = false) => _database.GetPlaylistHeaders(regularOnly);

    public PlaylistHeader? Find(long id) => _database.GetPlaylistHeader(id);

    public IReadOnlyList<PlaylistEntry> GetEntries(long id) => _database.GetPlaylistEntries(id);

    public long Create(string name)
    {
        long id = _database.CreatePlaylist(name.Trim(), DateTime.UtcNow);
        Raise();
        return id;
    }

    /// <summary>Smart playlist: isinya lagu yang cocok dengan aturannya, selalu dihitung ulang dari library.</summary>
    public long CreateSmart(string name, SmartPlaylistRules rules)
    {
        long id = _database.CreateSmartPlaylist(name.Trim(), rules, DateTime.UtcNow);
        Raise();
        return id;
    }

    public void UpdateSmart(long id, string name, SmartPlaylistRules rules)
    {
        _database.UpdateSmartPlaylist(id, name.Trim(), rules, DateTime.UtcNow);
        Raise();
    }

    /// <summary>Aturan smart playlist ini; null untuk playlist biasa.</summary>
    public SmartPlaylistRules? GetRules(long id) => _database.GetSmartPlaylistRules(id);

    /// <summary>Lagu yang cocok dengan aturan ini sekarang, misalnya untuk jumlah lagu di editor aturan.</summary>
    public IReadOnlyList<Track> Preview(SmartPlaylistRules rules) => _database.GetSmartPlaylistTracks(rules);

    /// <summary>Playlist biasa baru berisi lagu-lagu ini, misalnya salinan isi sebuah folder.</summary>
    public long? CreateWith(string name, IReadOnlyList<Track> tracks)
    {
        long? id = _database.CreatePlaylistWithTracks(name.Trim(), tracks.Select(t => t.FilePath).ToList(), DateTime.UtcNow);
        if (id is not null)
            Raise();
        return id;
    }

    public void Rename(long id, string name)
    {
        _database.RenamePlaylist(id, name.Trim(), DateTime.UtcNow);
        Raise();
    }

    public void Delete(long id)
    {
        _database.DeletePlaylist(id);
        Raise();
    }

    /// <summary>Berapa lagu dari <paramref name="tracks"/> yang sudah ada di playlist itu.</summary>
    public int CountExisting(long id, IReadOnlyList<Track> tracks)
    {
        var existing = new HashSet<string>(_database.GetPlaylistPaths(id), StringComparer.OrdinalIgnoreCase);
        return tracks.Count(t => existing.Contains(t.FilePath));
    }

    /// <summary>
    /// Menambahkan lagu ke akhir playlist. Dengan <paramref name="skipExisting"/>, lagu yang sudah ada di playlist
    /// (atau muncul dua kali di daftar ini) tidak ditambahkan lagi. Hasilnya jumlah lagu yang benar-benar ditambahkan,
    /// atau null bila dibatalkan karena ada lagu yang tidak lagi di library.
    /// </summary>
    public int? Add(long id, IReadOnlyList<Track> tracks, bool skipExisting)
    {
        var paths = tracks.Select(t => t.FilePath).ToList();
        if (skipExisting)
        {
            var seen = new HashSet<string>(_database.GetPlaylistPaths(id), StringComparer.OrdinalIgnoreCase);
            paths = paths.Where(seen.Add).ToList();
        }

        if (!_database.AddToPlaylist(id, paths, DateTime.UtcNow))
            return null;
        if (paths.Count > 0)
            Raise();
        return paths.Count;
    }

    public void Remove(long id, IReadOnlyCollection<long> itemIds)
    {
        _database.RemoveFromPlaylist(id, itemIds, DateTime.UtcNow);
        Raise();
    }

    public void Reorder(long id, IReadOnlyList<long> itemIdsInOrder)
    {
        _database.ReorderPlaylist(id, itemIdsInOrder, DateTime.UtcNow);
        Raise();
    }

    /// <summary>Isi playlist diubah langsung di database (folder library dipindah), jadi semua tampilan memuat ulang.</summary>
    public void NotifyChanged() => Raise();

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
