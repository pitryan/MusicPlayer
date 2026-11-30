using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using MusicPlayer.Library;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MusicPlayer.Helpers;

/// <summary>
/// Mengecilkan cover yang terlalu besar untuk ditanam di FLAC (lihat <see cref="CoverLimits"/>): disimpan ulang sebagai JPEG
/// berkualitas tinggi dengan resolusi aslinya, dan resolusinya baru diturunkan kalau masih terlalu besar. Bagian transparan
/// (PNG) diberi latar putih, karena JPEG tidak punya transparansi.
/// </summary>
internal static class CoverFitter
{
    private const double Quality = 0.92;

    // Paling banyak sekian kali encode; resolusi berikutnya ditaksir dari ukuran hasil sebelumnya
    private const int Attempts = 6;

    /// <summary>
    /// JPEG paling besar <paramref name="maxBytes"/> dari gambar ini, atau null kalau gambarnya tidak bisa dibaca atau tetap
    /// terlalu besar. Berjalan di thread pool (gambar besar butuh beberapa detik dan ratusan MB memori sementara).
    /// </summary>
    public static Task<byte[]?> FitAsync(byte[] image, int maxBytes) => Task.Run(() => FitCoreAsync(image, maxBytes));

    private static async Task<byte[]?> FitCoreAsync(byte[] image, int maxBytes)
    {
        try
        {
            using var input = new InMemoryRandomAccessStream();
            await input.WriteAsync(image.AsBuffer());
            input.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(input);

            double scale = 1;
            for (int attempt = 0; attempt < Attempts; attempt++)
            {
                byte[] jpeg = await EncodeAsync(decoder, scale);
                if (jpeg.Length <= maxBytes)
                    return jpeg;

                // Ukuran JPEG kira-kira sebanding dengan jumlah piksel: perkecil secukupnya, dengan sedikit cadangan
                scale *= Math.Min(0.9, Math.Sqrt((double)maxBytes / jpeg.Length) * 0.95);
                if (Math.Max(decoder.PixelWidth, decoder.PixelHeight) * scale < 300)
                    return null;
            }
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // bukan gambar yang bisa dibaca Windows
        }
    }

    private static async Task<byte[]> EncodeAsync(BitmapDecoder decoder, double scale)
    {
        // Sama seperti DeviceSender.ShrinkCoverAsync: ukuran dihitung dari orientasi tersimpan, lalu diputar menurut EXIF
        uint width = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale));
        uint height = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale));
        var transform = new BitmapTransform
        {
            ScaledWidth = width,
            ScaledHeight = height,
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        if (decoder.OrientedPixelWidth != decoder.PixelWidth)
            (width, height) = (height, width);
        byte[] pixels = data.DetachPixelData();
        OverWhite(pixels);

        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output,
            new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(Quality, Windows.Foundation.PropertyType.Single) });
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels);
        await encoder.FlushAsync();

        output.Seek(0);
        using var result = new MemoryStream();
        await output.AsStreamForRead().CopyToAsync(result);
        return result.ToArray();
    }

    /// <summary>Piksel BGRA premultiplied di atas latar putih: warna + (1 − alpha) × putih. Gambar tanpa transparansi tetap.</summary>
    private static void OverWhite(byte[] pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int alpha = pixels[i + 3];
            if (alpha == 255)
                continue;
            int white = 255 - alpha;
            pixels[i] = (byte)Math.Min(255, pixels[i] + white);
            pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + white);
            pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + white);
            pixels[i + 3] = 255;
        }
    }
}
