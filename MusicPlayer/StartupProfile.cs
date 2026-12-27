using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Windows.Storage;

namespace MusicPlayer;

/// <summary>
/// Hanya untuk build dengan -p:ProfileStartup=true. Semua titik ukur diambil di thread UI.
/// Compiler menghilangkan pemanggilannya dari build biasa.
/// </summary>
internal static class StartupProfile
{
    private static List<(string Name, long Tick)>? _marks = [];
    private static bool _finishing;

    [Conditional("APPMUS_PROFILE_STARTUP")]
    public static void Mark(string name) => _marks?.Add((name, Stopwatch.GetTimestamp()));

    [Conditional("APPMUS_PROFILE_STARTUP")]
    public static void TransportLoaded()
    {
        // TransportButtons juga dibuat di MiniPlayer dan fullscreen. Hanya ambil yang pertama.
        if (_finishing)
            return;
        _finishing = true;
        Mark("TransportLoaded");
        DispatcherQueue.GetForCurrentThread().TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            Mark("LowPriorityCallback");
            var completed = _marks!;
            _marks = null;
            _ = Task.Run(() => Save(completed));
        });
    }

    private static void Save(List<(string Name, long Tick)> marks)
    {
        try
        {
            var steps = new List<object>();
            long previous = marks[0].Tick;
            foreach (var (name, tick) in marks)
            {
                steps.Add(new
                {
                    Name = name,
                    ElapsedMs = Math.Round(Stopwatch.GetElapsedTime(marks[0].Tick, tick).TotalMilliseconds, 2),
                    StepMs = Math.Round(Stopwatch.GetElapsedTime(previous, tick).TotalMilliseconds, 2),
                });
                previous = tick;
            }
            string path = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "appmus-startup.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new { Environment.ProcessId, Steps = steps }));
        }
        catch (Exception)
        {
            // Kegagalan menyimpan profil tidak boleh mengganggu pemutar.
        }
    }
}
