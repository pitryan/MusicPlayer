using Microsoft.Data.Sqlite;

namespace MusicPlayer.Library.Tests;

public sealed class RescanProfileTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("AppMus-RescanTest-");
    private readonly string _source;
    private readonly string _song;

    public RescanProfileTests()
    {
        _source = Path.Combine(_root.FullName, "library.db");
        var folder = _root.CreateSubdirectory("Music");
        _song = Path.Combine(folder.FullName, "private-name.flac");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Scanner", "first.flac"), _song);
        var db = new LibraryDatabase(_source);
        db.AddFolder(folder.FullName);
        new LibraryScanner(db).Scan();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _source }.ToString());
        SqliteConnection.ClearPool(connection);
    }

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void Rescan_ReadOnlySource_ReportsSixRoundsWithoutNames()
    {
        byte[] before = File.ReadAllBytes(_source);
        using var output = new StringWriter();
        using (File.OpenRead(_source))
            ScanProfile.Rescan(_source, output);

        string csv = output.ToString();
        Assert.DoesNotContain(_root.FullName, csv);
        Assert.DoesNotContain(Path.GetFileName(_song), csv);
        string[] lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(7, lines.Length);
        for (int i = 0; i < 6; i++)
            Assert.StartsWith($"{i},unchanged,0,0,0,1,", lines[i + 1]);
        Assert.Equal(before, File.ReadAllBytes(_source));
        Assert.False(File.Exists(_source + "-wal"));
        Assert.False(File.Exists(_source + "-shm"));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("added")]
    [InlineData("missing")]
    [InlineData("unavailable")]
    [InlineData("-wal")]
    [InlineData("-journal")]
    public void Rescan_InconsistentSource_RejectsSampleWithoutWritingReport(string change)
    {
        switch (change)
        {
            case "changed": File.SetLastWriteTimeUtc(_song, File.GetLastWriteTimeUtc(_song).AddDays(-1)); break;
            case "added": File.Copy(_song, _song + ".flac"); break;
            case "missing": File.Delete(_song); break;
            case "unavailable": Directory.Move(Path.GetDirectoryName(_song)!, Path.Combine(_root.FullName, "Offline")); break;
            default: File.WriteAllText(_source + change, "pending"); break;
        }

        byte[] before = File.ReadAllBytes(_source);
        using var output = new StringWriter();
        Assert.Throws<InvalidOperationException>(() => ScanProfile.Rescan(_source, output));
        Assert.Empty(output.ToString());
        Assert.Equal(before, File.ReadAllBytes(_source));
    }
}
