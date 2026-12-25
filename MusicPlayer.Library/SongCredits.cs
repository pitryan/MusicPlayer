namespace MusicPlayer.Library;

/// <summary>Kredit penulis lagu di bawah lirik, seperti Apple Music: "Written by: Penulis Lirik, Komposer".</summary>
public static class SongCredits
{
    /// <summary>
    /// Penulis lirik, komposer, lalu penulis lagu (tag LYRICIST, COMPOSER, dan WRITER dari MusicBrainz, masing-masing bisa
    /// berisi beberapa nama), tanpa nama ganda. Null kalau semuanya kosong.
    /// </summary>
    public static string? WrittenBy(string? lyricist, string? composer, string? writer = null)
    {
        var names = new List<string>();
        foreach (string? value in new[] { lyricist, composer, writer })
        {
            foreach (string name in TagFields.Split(value ?? "", multiValue: true))
            {
                string trimmed = name.Trim();
                if (trimmed.Length > 0 && !names.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                    names.Add(trimmed);
            }
        }
        return names.Count == 0 ? null : "Written by: " + string.Join(", ", names);
    }
}
