using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

/// <summary>
/// Lagu yang dibuka dari luar aplikasi: "Open with" atau klik dua kali di Explorer (lihat App), dan file atau folder yang
/// di-drop ke jendela. Lagu yang ada di library memakai datanya dari sana; yang tidak ada dibaca langsung dari tag-nya,
/// tanpa ditambahkan ke library. Hanya dipakai dari UI thread.
/// </summary>
public sealed class FileOpener(LibraryDatabase database, PlaybackService playback)
{
    private CancellationTokenSource _selection = new();
    private Task _pending = Task.CompletedTask;

    /// <summary>
    /// Memutar file dan folder ini sebagai antrean baru, atau menambahkannya ke bawah Playing Next. File yang bukan audio
    /// dilewati; kalau tidak ada lagu sama sekali, tidak ada yang berubah.
    /// </summary>
    public Task OpenAsync(IReadOnlyList<string> paths, bool addToQueue = false)
    {
        // Play mengganti antrean. Add yang datang sesudahnya harus menunggu Play dan Add sebelumnya
        // supaya urutannya tidak ditentukan kecepatan baca masing-masing folder.
        if (!addToQueue && !_pending.IsCompleted)
        {
            _selection.Cancel();
            _selection.Dispose();
            _selection = new();
            _pending = Task.CompletedTask;
        }
        return _pending = OpenAfterAsync(_pending, paths, addToQueue, _selection.Token);
    }

    private async Task OpenAfterAsync(Task previous, IReadOnlyList<string> paths, bool addToQueue, CancellationToken token)
    {
        List<Track> tracks;
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            tracks = await Task.Run(() => AudioFiles.ToTracks(database, AudioFiles.Expand(paths, token), token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // misalnya folder yang di-drop tidak boleh dibaca: tidak ada yang berubah
        }
        // Pilihan baru juga bisa tiba setelah pembacaan selesai, sebelum callback kembali ke UI.
        if (token.IsCancellationRequested || tracks.Count == 0)
            return;

        if (!addToQueue)
        {
            playback.PlayQueue(tracks, 0);
            return;
        }

        // Kalau belum ada yang diputar, lagu pertama langsung diputar dan sisanya masuk antrean
        foreach (var track in tracks)
            playback.AddToQueue(track);
    }
}
