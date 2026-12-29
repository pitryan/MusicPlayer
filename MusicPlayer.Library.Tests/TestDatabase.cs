using Microsoft.Data.Sqlite;

namespace MusicPlayer.Library.Tests;

internal static class TestDatabase
{
    // xUnit menjalankan kelas berbeda bersamaan. Lepaskan hanya koneksi milik
    // database tes ini agar pembersihan folder tidak menutup database tes lain.
    internal static void ClearPool(string path)
    {
        if (!File.Exists(path))
            return;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        SqliteConnection.ClearPool(connection);
    }
}
