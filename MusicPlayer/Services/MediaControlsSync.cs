using System;
using System.ComponentModel;
using System.Threading.Tasks;
using MusicPlayer.Library;

namespace MusicPlayer.Services;

public enum MediaButton
{
    Play,
    Pause,
    Next,
    Previous,
}

public enum MediaStatus
{
    /// <summary>Tidak ada lagu yang dimuat.</summary>
    Closed,
    Playing,
    Paused,
}

/// <summary>Data lagu untuk panel media Windows. <see cref="Cover"/> berisi file gambar (JPEG/PNG) dari tag.</summary>
public sealed record MediaInfo(string Title, string Artist, string Album, string AlbumArtist, uint TrackNumber, byte[]? Cover);

/// <summary>
/// Kontrol media sistem: panel media Windows dan tombol media keyboard/headset. Implementasi aslinya
/// <see cref="WindowsMediaControls"/>; event-nya selalu dipicu di UI thread.
/// </summary>
public interface IMediaControls
{
    event EventHandler<MediaButton>? ButtonPressed;
    event EventHandler<TimeSpan>? SeekRequested;
    event EventHandler<bool>? ShuffleRequested;
    event EventHandler<RepeatMode>? RepeatRequested;

    void SetStatus(MediaStatus status);

    /// <summary>Null mengosongkan panel media (tidak ada lagu).</summary>
    Task SetInfoAsync(MediaInfo? info);

    void SetTimeline(TimeSpan position, TimeSpan duration);

    void SetShuffle(bool enabled);

    void SetRepeat(RepeatMode mode);
}

/// <summary>Bagian pemutar yang terhubung ke kontrol media Windows, tanpa ketergantungan WinUI.</summary>
public interface IMediaPlayback : INotifyPropertyChanged
{
    Track? CurrentTrack { get; }
    bool IsPlaying { get; }
    double PositionSeconds { get; }
    double DurationSeconds { get; }
    bool IsShuffle { get; set; }
    RepeatMode RepeatMode { get; set; }

    /// <summary>Posisi, durasi dan status sudah diperbarui bersama. True untuk perubahan langsung di luar timer.</summary>
    event Action<bool>? TimelineUpdated;

    void TogglePlayPause();
    void Next();
    void Previous();
    void SeekTo(TimeSpan position);
}

/// <summary>
/// Menyamakan kontrol media sistem dengan PlaybackService, dua arah: lagu, status, posisi, shuffle, dan repeat ke panel
/// media Windows; tombol media dan perintah dari panel itu ke PlaybackService. Terpisah dari API Windows supaya bisa
/// diuji dengan kontrol tiruan.
/// </summary>
public sealed class MediaControlsSync
{
    // Panel media Windows tidak menghitung posisi sendiri dengan tepat; diperbarui berkala dan setiap kali melompat
    private static readonly TimeSpan TimelineInterval = TimeSpan.FromSeconds(5);
    private const double JumpThresholdSeconds = 2;

    private readonly IMediaPlayback _playback;
    private readonly IMediaControls _controls;
    private readonly Func<string, byte[]?> _readCover;
    private readonly TimeProvider _clock;
    private MediaStatus? _reportedStatus;
    private double _reportedPosition;
    private double _reportedDuration;
    private long _reportedAt;
    private int _infoRequest;

    /// <param name="readCover">Membaca cover dari file lagu (CoverArt.TryRead); dipanggil di luar UI thread.</param>
    public MediaControlsSync(IMediaPlayback playback, IMediaControls controls, Func<string, byte[]?> readCover,
        TimeProvider? clock = null)
    {
        _playback = playback;
        _controls = controls;
        _readCover = readCover;
        _clock = clock ?? TimeProvider.System;

        controls.ButtonPressed += (_, button) => OnButton(button);
        controls.SeekRequested += (_, position) => _playback.SeekTo(position);
        controls.ShuffleRequested += (_, enabled) => _playback.IsShuffle = enabled;
        controls.RepeatRequested += (_, mode) => _playback.RepeatMode = mode;
        playback.PropertyChanged += OnPlaybackChanged;
        playback.TimelineUpdated += ReportTimeline;

        LoadTask = UpdateInfoAsync();
        ReportTimeline(force: true);
        controls.SetShuffle(playback.IsShuffle);
        controls.SetRepeat(playback.RepeatMode);
    }

    /// <summary>Pemuatan info lagu yang terakhir (termasuk cover). Hanya untuk tes.</summary>
    internal Task LoadTask { get; private set; }

    private void OnButton(MediaButton button)
    {
        switch (button)
        {
            // Tombol Play/Pause di keyboard dikirim Windows sebagai Play atau Pause sesuai status yang kita laporkan;
            // dicek lagi di sini supaya tekanan ganda tidak membalik keadaan
            case MediaButton.Play when !_playback.IsPlaying:
            case MediaButton.Pause when _playback.IsPlaying:
                _playback.TogglePlayPause();
                break;
            case MediaButton.Next:
                _playback.Next();
                break;
            case MediaButton.Previous:
                _playback.Previous();
                break;
        }
    }

    private void OnPlaybackChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IMediaPlayback.CurrentTrack):
                LoadTask = UpdateInfoAsync();
                break;
            case nameof(IMediaPlayback.IsShuffle):
                _controls.SetShuffle(_playback.IsShuffle);
                break;
            case nameof(IMediaPlayback.RepeatMode):
                _controls.SetRepeat(_playback.RepeatMode);
                break;
        }
    }

    /// <summary>Info tampil langsung tanpa cover, lalu sekali lagi setelah cover terbaca (membaca tag bisa lambat).</summary>
    private async Task UpdateInfoAsync()
    {
        // Path saja tidak cukup saat A → B → A atau saat tag file yang sama diedit.
        int request = ++_infoRequest;
        var track = _playback.CurrentTrack;
        if (track is null)
        {
            await _controls.SetInfoAsync(null);
            return;
        }

        var info = new MediaInfo(track.DisplayTitle, track.DisplayArtist, track.DisplayAlbum,
            track.AlbumArtist ?? track.DisplayArtist, (uint)Math.Max(track.TrackNumber ?? 0, 0), null);
        await _controls.SetInfoAsync(info);
        if (request != _infoRequest)
            return;

        byte[]? cover = await Task.Run(() => _readCover(track.FilePath));
        if (cover is not null && request == _infoRequest)
            await _controls.SetInfoAsync(info with { Cover = cover });
    }

    private void ReportTimeline(bool force)
    {
        var status = _playback.CurrentTrack is null ? MediaStatus.Closed
            : _playback.IsPlaying ? MediaStatus.Playing : MediaStatus.Paused;
        if (status != _reportedStatus)
        {
            _controls.SetStatus(status);
            _reportedStatus = status;
            force = true;
        }

        double position = _playback.PositionSeconds;
        double duration = _playback.DurationSeconds;
        long now = _clock.GetTimestamp();
        if (!force && duration == _reportedDuration)
        {
            if (position == _reportedPosition)
                return;
            // Batasi hanya gerak normal dari timer. Seek dan pergantian lagu selalu langsung.
            var elapsed = _clock.GetElapsedTime(_reportedAt, now);
            double expected = _reportedPosition + elapsed.TotalSeconds;
            if (status == MediaStatus.Playing && elapsed < TimelineInterval
                && Math.Abs(position - expected) <= JumpThresholdSeconds)
                return;
        }

        _reportedPosition = position;
        _reportedDuration = duration;
        _reportedAt = now;
        _controls.SetTimeline(TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(duration));
    }
}
