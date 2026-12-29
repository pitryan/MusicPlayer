using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using MusicPlayer.Library;
using Windows.Storage.Streams;

namespace MusicPlayer.Services;

/// <summary>Mengubah cover sebuah lagu menjadi gambar yang bisa ditampilkan.</summary>
public static class CoverImageLoader
{
    /// <summary>
    /// Membaca cover di thread latar (supaya UI tidak tersendat), lalu men-decode gambarnya
    /// hanya selebar yang dibutuhkan. Harus dipanggil dari UI thread.
    /// </summary>
    public static async Task<BitmapImage?> LoadAsync(string trackPath, int decodePixelWidth) =>
        (await LoadWithSizeAsync(trackPath, decodePixelWidth)).Image;

    internal static async Task<(BitmapImage? Image, long EncodedBytes)> LoadWithSizeAsync(string trackPath, int decodePixelWidth)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using var output = stream.AsStreamForWrite();
            bool found = await Task.Run(() =>
            {
                if (!CoverArt.TryCopyTo(trackPath, output))
                    return false;
                output.Flush();
                return true;
            });
            if (!found)
                return default;
            long encodedBytes = checked((long)stream.Size);
            return (await DecodeAsync(stream, decodePixelWidth), encodedBytes);
        }
        catch (Exception)
        {
            return default; // file bisa berubah saat dibaca atau berisi gambar rusak
        }
    }

    /// <summary>Gambar dari isi file gambar (JPEG/PNG), misalnya cover di editor tag. Harus dipanggil dari UI thread.</summary>
    public static async Task<BitmapImage?> FromBytesAsync(byte[] data, int decodePixelWidth)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(data.AsBuffer());
            return await DecodeAsync(stream, decodePixelWidth);
        }
        catch (Exception)
        {
            return null; // gambar rusak atau formatnya tidak didukung
        }
    }

    private static async Task<BitmapImage> DecodeAsync(IRandomAccessStream stream, int decodePixelWidth)
    {
        stream.Seek(0);
        var image = new BitmapImage { DecodePixelWidth = decodePixelWidth };
        await image.SetSourceAsync(stream);
        return image;
    }
}
