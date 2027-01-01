using System;
using System.Collections.Generic;
using System.Linq;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

// Satu entri riwayat Frame. Jangan tahan Page, kontrol WinUI, atau bitmap selagi detail terbuka.
internal sealed class SearchSession(string query)
{
    private SearchResults? _results;

    public string Query { get; private set; } = query.Trim();
    public int? LibraryVersion { get; private set; }
    public SearchPosition? Position { get; set; }

    public bool ChangeQuery(string text)
    {
        string next = text.Trim();
        if (next == Query)
            return false;

        Query = next;
        _results = null;
        LibraryVersion = null;
        Position = null;
        return true;
    }

    public SearchResults Results(LibraryDatabase database, int libraryVersion)
    {
        if (_results is null || LibraryVersion != libraryVersion)
        {
            _results = Query.Length == 0 ? SearchResults.Empty : SearchResults.Read(database, Query);
            LibraryVersion = libraryVersion;
        }
        return _results;
    }
}

internal sealed record SearchResults(IReadOnlyList<ArtistSummary> Artists, IReadOnlyList<AlbumSummary> Albums,
    IReadOnlyList<Track> Songs)
{
    public static SearchResults Empty { get; } = new(Array.Empty<ArtistSummary>(), Array.Empty<AlbumSummary>(), Array.Empty<Track>());

    public static SearchResults Read(LibraryDatabase database, string query)
    {
        bool Matches(string text) => text.Contains(query, StringComparison.CurrentCultureIgnoreCase);

        var albums = database.GetAlbums();
        return new(
            LibraryDatabase.ArtistsFromAlbums(albums).Where(a => Matches(a.DisplayName)).Take(12).ToArray(),
            albums.Where(a => Matches(a.Title) || Matches(a.DisplayArtist)).Take(12).ToArray(),
            database.Search(query, 50));
    }
}

// Nama album bisa sama, indeks hasil bisa bergeser sesudah scan.
internal abstract record SearchTarget
{
    public sealed record Artist(string Name) : SearchTarget;
    public sealed record Album(string ArtistName, string Title) : SearchTarget;
    public sealed record Song(string Path) : SearchTarget;
}

internal sealed record SearchPosition(double Offset, string? SelectedSong, SearchTarget? Target, double TargetTop);
