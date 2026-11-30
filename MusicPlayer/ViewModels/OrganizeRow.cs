using MusicPlayer.Library;

namespace MusicPlayer.ViewModels;

/// <summary>Satu lagu di pratinjau Organize Files: path lama dan path baru (relatif terhadap folder library), atau alasannya dilewati.</summary>
public sealed class OrganizeRow
{
    public required string Old { get; init; }

    public required string New { get; init; }

    /// <summary>Alasan dilewati, kosong untuk lagu yang dipindah.</summary>
    public string Problem { get; init; } = "";

    public bool HasProblem => Problem.Length > 0;
}

/// <summary>Satu artis di daftar romaji Organize Files. <see cref="Romaji"/> diedit langsung oleh pengguna.</summary>
public sealed class RomajiRow
{
    public required OrganizeArtist Artist { get; init; }

    public string Name => Artist.Name;

    public string Romaji { get; set; } = "";

    /// <summary>Asal romaji-nya sekarang, misalnya "From MusicBrainz".</summary>
    public string Source { get; init; } = "";

    /// <summary>Ditulis sendiri oleh pengguna, jadi bisa dikembalikan ke yang otomatis.</summary>
    public bool CanReset => Artist.Source == RomajiSource.User;
}
