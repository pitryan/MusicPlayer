using System.Text.Json;

namespace MusicPlayer.Library;

/// <summary>
/// Antrean pemutar yang disimpan saat aplikasi ditutup, supaya bisa dilanjutkan saat dibuka lagi (lihat
/// TrackQueue.Snapshot dan Restore). Shuffle, repeat, dan Autoplay disimpan terpisah.
/// </summary>
public sealed record PlaybackSession(string Current, TimeSpan Position, IReadOnlyList<string> Previous, IReadOnlyList<SessionEntry> UpNext)
{
    // Sesi versi 1 yang lama hanya memulihkan lagu dari database. Jangan menebak dari path
    // yang hilang karena pengguna bisa saja telah mengeluarkan folder itu dari library.
    public IReadOnlyList<string> ExternalPaths { get; init; } = [];
}

/// <summary>Satu baris Playing Next di <see cref="PlaybackSession"/>.</summary>
/// <param name="OriginalIndex">
/// Urutan baris ini sebelum Playing Next diacak, untuk dikembalikan saat shuffle dimatikan; -1 kalau baris ini tidak
/// punya urutan asli (ditambahkan selama shuffle aktif, atau shuffle mati).
/// </param>
public sealed record SessionEntry(string Path, bool IsAutoplay, int OriginalIndex);

/// <summary>
/// Menyimpan dan membaca <see cref="PlaybackSession"/> sebagai file JSON. JSON ditulis dan dibaca manual (bukan
/// JsonSerializer), seperti LyricsCache, supaya tetap jalan saat aplikasi di-publish dengan trimming.
/// </summary>
public static class PlaybackSessionFile
{
    private const int Version = 1;

    /// <summary>Null kalau belum ada sesi, file-nya rusak, atau dari versi format lain.</summary>
    public static PlaybackSession? Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;

            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = json.RootElement;
            if (root.GetProperty("version").GetInt32() != Version)
                return null;

            string? current = root.TryGetProperty("current", out var file) ? ReadPath(file) : null;
            var position = TimeSpan.Zero;
            if (current is not null && root.TryGetProperty("positionMs", out var time)
                && time.ValueKind == JsonValueKind.Number && time.TryGetInt64(out long ms)
                && ms >= 0 && ms <= TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond)
                position = TimeSpan.FromTicks(ms * TimeSpan.TicksPerMillisecond);

            var upNext = new List<SessionEntry>();
            if (root.TryGetProperty("upNext", out var next) && next.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in next.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !item.TryGetProperty("path", out var entry) || ReadPath(entry) is not { } song
                        || !item.TryGetProperty("autoplay", out var autoplay) || autoplay.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                        || !item.TryGetProperty("original", out var index) || index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out int original))
                        continue;

                    // Sama seperti TrackQueue.Restore bila lagu sekarang hilang. Posisi
                    // lama tidak berlaku untuk lagu berikutnya, termasuk duplikatnya.
                    if (current is null)
                        current = song;
                    else
                        upNext.Add(new SessionEntry(song, autoplay.GetBoolean(), original));
                }
            }
            if (current is null)
                return null;

            return new PlaybackSession(current, position, ReadPaths(root, "previous"), upNext)
            {
                ExternalPaths = ReadPaths(root, "external")
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null; // file rusak atau tidak terbaca: aplikasi mulai tanpa sesi
        }
    }

    private static IReadOnlyList<string> ReadPaths(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var items) || items.ValueKind != JsonValueKind.Array)
            return [];

        var paths = new List<string>(items.GetArrayLength());
        foreach (var item in items.EnumerateArray())
        {
            if (ReadPath(item) is { } path)
                paths.Add(path);
        }
        return paths;
    }

    private static string? ReadPath(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            string? path = item.GetString();
            return string.IsNullOrWhiteSpace(path) || path.AsSpan().ContainsAnyInRange('\0', '\u001f') ? null : path;
        }
        catch (InvalidOperationException)
        {
            return null; // misalnya satu escape UTF-16 rusak di tengah antrean
        }
    }

    /// <summary>
    /// Disimpan sebisanya: kalau gagal (misalnya disk penuh), sesi sebelumnya tetap ada. Null menghapus sesi yang tersimpan
    /// (tidak ada lagu yang diputar).
    /// </summary>
    public static void Save(string path, PlaybackSession? session)
    {
        try
        {
            if (session is null)
            {
                File.Delete(path);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", Version);
                writer.WriteString("current", session.Current);
                writer.WriteNumber("positionMs", session.Position.Ticks / TimeSpan.TicksPerMillisecond);
                if (session.ExternalPaths.Count > 0)
                {
                    writer.WriteStartArray("external");
                    foreach (string file in session.ExternalPaths)
                        writer.WriteStringValue(file);
                    writer.WriteEndArray();
                }
                writer.WriteStartArray("previous");
                foreach (string previous in session.Previous)
                    writer.WriteStringValue(previous);
                writer.WriteEndArray();
                writer.WriteStartArray("upNext");
                foreach (var entry in session.UpNext)
                {
                    writer.WriteStartObject();
                    writer.WriteString("path", entry.Path);
                    writer.WriteBoolean("autoplay", entry.IsAutoplay);
                    writer.WriteNumber("original", entry.OriginalIndex);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            // Ditulis ke file sementara dulu, supaya tidak ada file setengah jadi kalau aplikasi ditutup di tengah jalan
            string temporary = path + ".tmp";
            using (var file = File.Create(temporary))
                buffer.WriteTo(file);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
