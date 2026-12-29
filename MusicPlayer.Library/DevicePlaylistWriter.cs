using System.Text;

namespace MusicPlayer.Library;

public sealed record DevicePlaylistResult(string? Path, int Omitted, int KeptOld);

/// <summary>Menulis M3U dari hasil satu kiriman. Urutan dan duplikat mengikuti playlist, bukan urutan penyalinan.</summary>
public sealed class DevicePlaylistWriter
{
    private readonly DeviceSyncState _state;
    private readonly Dictionary<string, DeviceSongState> _songs;
    private readonly HashSet<string> _failed;
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public DevicePlaylistWriter(DeviceSyncState state, DeviceSendResult result)
    {
        _state = state;
        _songs = state.Songs.ToDictionary(s => s.Track.FilePath, StringComparer.OrdinalIgnoreCase);
        _failed = new HashSet<string>(result.Skipped.Concat(result.Rejected), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Batasi juga lirik baru hanya untuk lagu di playlist yang dipilih.</summary>
    public static DeviceSyncState SelectTracks(DeviceSyncState state, IEnumerable<Track> tracks)
    {
        var selected = tracks.Select(t => t.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var songs = state.Songs.Where(s => selected.Contains(s.Track.FilePath)).ToList();
        var existing = songs.Where(s => s.Status == DeviceSongStatus.Synced)
            .Select(s => s.DevicePath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return state with
        {
            Songs = songs,
            NewLyrics = state.NewLyrics.Where(i => i.SongPath is { } path && existing.Contains(path)).ToList(),
        };
    }

    public async Task<DevicePlaylistResult> WriteAsync(string name, IReadOnlyList<Track> tracks, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var entries = new List<DevicePlaylistEntry>(tracks.Count);
        int keptOld = 0;
        foreach (var track in tracks)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!_songs.TryGetValue(track.FilePath, out var song) || song.Status == DeviceSongStatus.Conflict)
                continue;
            bool existing = song.Status == DeviceSongStatus.Synced;
            bool fallback = !existing && _failed.Contains(song.Target);
            string? path = existing || fallback ? song.DevicePath : song.Target;
            if (path is null || !Available(song, path, existing, fallback))
                continue;
            if (fallback)
                keptOld++;
            entries.Add(new DevicePlaylistEntry(track, path));
        }
        int omitted = tracks.Count - entries.Count;
        // Jangan kosongkan daftar yang masih bisa diputar jika seluruh kiriman gagal.
        if (entries.Count == 0 && omitted > 0)
            return new DevicePlaylistResult(null, omitted, 0);

        string stem = M3uPlaylist.SafeFileName(name);
        string pathToWrite;
        string? previous;
        for (int n = 1; ; n++)
        {
            cancellation.ThrowIfCancellationRequested();
            string fileName = n == 1 ? stem : $"{stem} ({n})";
            pathToWrite = Path.Combine(_state.Root, fileName + ".m3u");
            if (_used.Contains(pathToWrite) || Directory.Exists(pathToWrite))
                continue;
            bool exists = File.Exists(pathToWrite);
            previous = exists ? ReadOwned(pathToWrite, name) : null;
            if (!exists || previous is not null)
                break;
        }
        string text = M3uPlaylist.WriteForDevice(entries, name, _state.Root);
        if (text != previous)
        {
            string temporary = Path.Combine(_state.Root, $".{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllTextAsync(temporary, text, Utf8, cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (previous is not null && ReadOwned(pathToWrite, name) != previous)
                    throw new IOException($"The playlist {Path.GetFileName(pathToWrite)} changed while sending.");
                File.Move(temporary, pathToWrite, overwrite: previous is not null);
            }
            catch
            {
                DeviceCopy.TryDelete(temporary);
                throw;
            }
        }
        _used.Add(pathToWrite);
        return new DevicePlaylistResult(pathToWrite, omitted, keptOld);
    }

    private bool Available(DeviceSongState song, string path, bool existing, bool fallback)
    {
        if (!LibraryPaths.IsUnder(path, _state.Root))
            return false;
        string relative = path[_state.Root.Length..];
        if (!_state.Manifest.Files.TryGetValue(relative, out var known) || !known.Matches(path))
            return false;
        if (existing)
            return true;
        bool ours = _state.Manifest.Copies.TryGetValue(relative, out var record)
            && string.Equals(DeviceCopy.CurrentSource(record, known, _state.MovedOnPc), song.Track.FilePath, StringComparison.OrdinalIgnoreCase);
        return fallback ? ours || DeviceCopy.IsSameSong(song.Track, known, 5) : ours;
    }

    // Tanpa #PLAYLIST yang cocok, termasuk berkas yang tak bisa dibaca, anggap milik orang lain.
    private static string? ReadOwned(string path, string name)
    {
        try
        {
            if (new FileInfo(path).Length > M3uPlaylist.MaxBytes)
                return null;
            string text = File.ReadAllText(path, Utf8);
            return M3uPlaylist.ReadTitle(text) == name.Trim() ? text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }
}
