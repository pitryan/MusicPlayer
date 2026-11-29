namespace MusicPlayer.Library.Tests;

/// <summary>Lirik dari LRCLIB disimpan sebagai .lrc di sebelah lagunya (lihat LyricsFinder.SaveAsLrcFile).</summary>
public sealed class LyricsFileSaveTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MusicPlayer.Library.Tests", Guid.NewGuid().ToString("N"));

    public LyricsFileSaveTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void SyncedLyrics_AreSavedNextToTheSong_AndReadBackAsTheSameLines()
    {
        var track = Song("01 勇者.flac");
        var lyrics = LrcParser.Parse("[00:01.00]一行目\n[00:05.50]二行目");

        string? path = LyricsFinder.SaveAsLrcFile(track, lyrics);

        Assert.Equal(Path.Combine(_folder, "01 勇者.lrc"), path);
        var found = new LyricsFinder(null, null).FindLocal(track);
        Assert.Equal(LyricsSource.LrcFile, found!.Source);
        Assert.Equal(lyrics.Lines, found.Lyrics.Lines);
        Assert.False(File.ReadAllBytes(path!).AsSpan().StartsWith("﻿"u8)); // UTF-8 tanpa BOM
    }

    [Fact]
    public void ExistingLrcFile_IsNeverReplaced()
    {
        var track = Song("01 勇者.flac");
        string existing = Path.Combine(_folder, "01 勇者.lrc");
        File.WriteAllText(existing, "[00:01.00]my own timing");

        Assert.Null(LyricsFinder.SaveAsLrcFile(track, LrcParser.Parse("[00:02.00]downloaded")));
        Assert.Equal("[00:01.00]my own timing", File.ReadAllText(existing));
    }

    private Track Song(string name)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, []);
        return new Track { FilePath = path, FolderPath = _folder };
    }
}
