using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using MusicPlayer.Library;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MusicPlayer.Helpers;

/// <summary>
/// Mengecilkan cover yang terlalu besar untuk ditanam di file lagu (lihat <see cref="CoverLimits"/>): disimpan ulang sebagai
/// JPEG berkualitas tinggi dengan resolusi aslinya, dan resolusinya baru diturunkan bertahap kalau masih terlalu besar.
/// Gambarnya tetap sama; yang berubah hanya ukuran file-nya.
/// </summary>
internal static class CoverFitter
{
    private const double Quality = 0.92;

    // Lebar dan tinggi dikalikan ini satu per satu sampai hasilnya muat (1 = resolusi asli)
    private static readonly double[] Scales = [1, 0.85, 0.7, 0.6, 0.5, 0.4, 0.3, 0.2];

    /// <summary>
    /// JPEG paling besar <see cref="CoverLimits.TargetBytes"/> dari gambar ini, atau null kalau gambarnya tidak bisa dibaca atau
    /// tetap terlalu besar.
    /// </summary>
    public static async Task<byte[]?> FitAsync(byte[] image)
    {
        try
        {
            using var input = new InMemoryRandomAccessStream();
            await input.WriteAsync(image.AsBuffer());
            input.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(input);

            foreach (double scale in Scales)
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
                var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
                    ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
                if (decoder.OrientedPixelWidth != decoder.PixelWidth)
                    (width, height) = (height, width);

                using var output = new InMemoryRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output,
                    new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(Quality, Windows.Foundation.PropertyType.Single) });
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels.DetachPixelData());
                await encoder.FlushAsync();

                if (output.Size > CoverLimits.TargetBytes)
                    continue;
                output.Seek(0);
                using var result = new MemoryStream();
                await output.AsStreamForRead().CopyToAsync(result);
                return result.ToArray();
            }
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // bukan gambar yang bisa dibaca Windows
        }
    }
}
