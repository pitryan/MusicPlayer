using System.Security.Cryptography;

namespace MusicPlayer.Library;

/// <summary>
/// Keputusan untuk satu .lrc. Kepemilikan audio tidak membuktikan bahwa lirik di sebelahnya boleh
/// ditimpa. Hanya salinan lirik yang terakhir dikirim dari PC dan masih identik yang boleh diperbarui.
/// </summary>
internal sealed record DeviceLyrics(string Pc, string? Old, string Target, string? PcHash, string? OldHash, string? TargetHash)
{
    public static DeviceLyrics Inspect(string pc, string? old, string target)
    {
        if (string.Equals(old, target, StringComparison.OrdinalIgnoreCase))
            old = null;
        return new(pc, old, target, Digest(pc), old is null ? null : Digest(old), Digest(target));
    }

    public bool Conflicts(string? lastSent) =>
        (OldHash is not null && ((PcHash is not null && OldHash != PcHash) || (TargetHash is not null && OldHash != TargetHash)))
        || (PcHash is not null && TargetHash is not null && PcHash != TargetHash && TargetHash != lastSent);

    public DeviceCopyItem? Copy
    {
        get
        {
            string? hash = PcHash ?? OldHash;
            if (hash is null || hash == TargetHash)
                return null;
            string from = PcHash is null ? Old! : Pc;
            return new DeviceCopyItem(from, Target, new FileInfo(from).Length, IsSong: false, Overwrite: TargetHash is not null);
        }
    }

    private string? Expected => PcHash ?? OldHash ?? TargetHash;

    // Kesamaan isi saja tidak memberikan hak untuk mengganti .lrc yang sudah ada di perangkat.
    public string? SentHash(string? previous) => PcHash != TargetHash || PcHash == previous ? PcHash : null;

    // Pasang lirik lebih dulu. Jika audio tidak bisa dipasang, kembalikan lirik yang
    // dikelola aplikasi. Jangan menyentuh berkas yang diubah pengguna selama proses ini.
    public void InstallPair(string? temporary, Action installAudio)
    {
        if (Digest(Pc) != PcHash || (Old is not null && Digest(Old) != OldHash))
            throw Changed();
        string? current = Digest(Target);
        if (current == Expected)
        {
            // Termasuk dua format lagu yang berbagi satu .lrc.
            installAudio();
            return;
        }
        if (temporary is null || current != TargetHash || Digest(temporary) != Expected)
            throw Changed();

        string? backup = null;
        bool placed = false, finished = false;
        try
        {
            if (current is not null)
            {
                // Berbeda dari .copying.lrc, cadangan yang tidak bisa dikembalikan (misalnya
                // perangkat terlepas) tetap tersedia saat indeks perangkat dibaca kembali.
                backup = Path.Combine(Path.GetDirectoryName(Target)!, $"{Guid.NewGuid():N}.lrc.bak");
                File.Copy(Target, backup);
                if (Digest(backup) != current || Digest(Target) != current)
                    throw Changed();
            }
            File.Move(temporary, Target, overwrite: backup is not null);
            placed = true;
            if (!Installed())
                throw Changed();
            installAudio();
            finished = true;
        }
        catch
        {
            if (placed && Digest(Target) == Expected)
            {
                if (backup is not null)
                    File.Move(backup, Target, overwrite: true);
                else if (Digest(Pc) == Expected || (Old is not null && Digest(Old) == Expected))
                    DeviceCopy.TryDelete(Target);
            }
            throw;
        }
        finally
        {
            if (backup is not null && (!placed || finished))
                DeviceCopy.TryDelete(backup);
        }

        IOException Changed() => new($"Lyrics changed while sending {Path.GetFileName(Target)}. Refresh the device and try again.");
    }

    public bool Installed() => Digest(Target) == Expected && (Old is null || Digest(Old) == OldHash);

    public static string? Digest(string path)
    {
        if (!File.Exists(path))
            return null;
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
}
