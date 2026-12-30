using System;
using MusicPlayer.Library;
using NAudio.Wave;

namespace MusicPlayer.Services;

public sealed partial class QualityCheckService
{
    // Enam potongan 6 detik: cukup mewakili satu lagu, dan selesai dalam sekitar satu detik
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(6);

    // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT: sampel float di dalam WAVEFORMATEXTENSIBLE
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>
    /// Membaca file lewat decoder Windows yang sama dengan pemutar (jadi formatnya persis seperti yang diputar), lalu
    /// menganalisis beberapa potongannya.
    /// </summary>
    public static QualityReport AnalyzeFile(string path)
    {
        using var reader = new MediaFoundationReader(path);
        var format = reader.WaveFormat;
        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
            || (format is WaveFormatExtensible extensible && extensible.SubFormat == FloatSubFormat);
        int bits = format.BitsPerSample;
        var analyzer = new QualityAnalyzer(format.SampleRate, format.Channels, bits, isFloat);

        var buffer = new byte[(int)(format.SampleRate * SegmentLength.TotalSeconds) * format.BlockAlign];
        foreach (var start in QualityAnalyzer.SegmentStarts(reader.TotalTime, SegmentLength))
        {
            reader.CurrentTime = start;
            int filled = 0;
            while (filled < buffer.Length)
            {
                int read = reader.Read(buffer, filled, buffer.Length - filled);
                if (read <= 0)
                    break;
                filled += read;
            }
            filled -= filled % format.BlockAlign;

            var bytes = buffer.AsSpan(0, filled);
            if (isFloat)
                analyzer.AddSegment(PcmDecode.ToFloats(bytes));
            else
                analyzer.AddSegment(PcmDecode.ToInts(bytes, bits));
        }
        return analyzer.Finish();
    }
}
