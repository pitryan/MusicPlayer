using System.ComponentModel;
using MusicPlayer.Services;

namespace MusicPlayer.Library.Tests;

public sealed class MediaControlsSyncTests
{
    private static Track Song(string path, string title = "Track") =>
        new() { FilePath = path, FolderPath = "Music", Title = title, Artist = "Artist", Album = "Album" };

    [Fact]
    public void GaplessPublishesOnlyTheNewPositionAndDurationTogether()
    {
        var playback = new Playback();
        playback.Switch(Song("A"), 274.9, 275);
        var controls = new Controls();
        _ = new MediaControlsSync(playback, controls, _ => null);
        controls.Timeline.Clear();

        playback.Switch(Song("B"), 0.2, 191);

        Assert.Equal((0.2, 191d), Assert.Single(controls.Timeline));
        Assert.Equal(MediaStatus.Playing, controls.Status);
    }

    [Fact]
    public void DurationCorrectionDoesNotWaitForAnotherPositionChange()
    {
        var playback = new Playback();
        playback.Switch(Song("A"), 0, 1, playing: false);
        var controls = new Controls();
        _ = new MediaControlsSync(playback, controls, _ => null);
        controls.Timeline.Clear();

        playback.Refresh(0, 191, playing: false, immediate: false);

        Assert.Equal((0d, 191d), Assert.Single(controls.Timeline));
    }

    [Fact]
    public void SmallSeeksFromTheAppAndWindowsArePublishedOnceEvenWhilePaused()
    {
        var playback = new Playback();
        playback.Switch(Song("A"), 1, 60, playing: false);
        var controls = new Controls();
        _ = new MediaControlsSync(playback, controls, _ => null);
        controls.Timeline.Clear();

        playback.SeekTo(TimeSpan.FromSeconds(1.2));
        controls.Seek(1.4);

        Assert.Equal([(1.2, 60d), (1.4, 60d)], controls.Timeline);
        Assert.Equal(MediaStatus.Paused, controls.Status);
    }

    [Fact]
    public void TimerLimitsNormalProgressButReportsUnexpectedJumpsImmediately()
    {
        var playback = new Playback();
        playback.Switch(Song("A"), 0, 60);
        var controls = new Controls();
        var clock = new Clock();
        _ = new MediaControlsSync(playback, controls, _ => null, clock);
        controls.Timeline.Clear();

        for (int i = 1; i <= 20; i++)
        {
            clock.Advance(0.25);
            playback.Refresh(i * 0.25, 60, playing: true, immediate: false);
        }
        Assert.Equal((5d, 60d), Assert.Single(controls.Timeline));

        clock.Advance(0.25);
        playback.Refresh(18, 60, playing: true, immediate: false);
        Assert.Equal((18d, 60d), controls.Timeline.Last());
    }

    [Fact]
    public async Task NextAndPreviousUpdateMetadataEvenWhenTimingsMatch()
    {
        var playback = new Playback();
        var a = Song("A", "First");
        var b = Song("B", "Second") with { AlbumArtist = "Band", TrackNumber = 7 };
        playback.Switch(a, 0, 120);
        playback.OnNext = () => playback.Switch(b, 0, 120);
        playback.OnPrevious = () => playback.Switch(a, 0, 120);
        var controls = new Controls();
        var sync = new MediaControlsSync(playback, controls, path => path == "A" ? [1] : null);
        await sync.LoadTask;
        controls.Timeline.Clear();

        controls.Press(MediaButton.Next);
        await sync.LoadTask;
        Assert.Equal(new MediaInfo("Second", "Artist", "Album", "Band", 7, null), controls.Info);
        controls.Press(MediaButton.Previous);
        await sync.LoadTask;
        Assert.Equal("First", controls.Info?.Title);
        Assert.Equal(new byte[] { 1 }, controls.Info?.Cover);
        Assert.Equal([(0d, 120d), (0d, 120d)], controls.Timeline);
    }

    [Fact]
    public void PauseAndPlayAreIdempotentAndIdleTicksStayQuiet()
    {
        var playback = new Playback();
        playback.Switch(Song("A"), 12, 60);
        var controls = new Controls();
        var clock = new Clock();
        _ = new MediaControlsSync(playback, controls, _ => null, clock);
        controls.Timeline.Clear();

        controls.Press(MediaButton.Pause);
        controls.Press(MediaButton.Pause);
        clock.Advance(30);
        playback.Refresh(12, 60, playing: false, immediate: false);
        Assert.Equal(MediaStatus.Paused, controls.Status);
        Assert.Single(controls.Timeline);
        controls.Press(MediaButton.Play);
        controls.Press(MediaButton.Play);
        Assert.Equal(MediaStatus.Playing, controls.Status);
        Assert.Equal(2, controls.Timeline.Count);
        controls.Shuffle(true);
        controls.Repeat(RepeatMode.One);
        Assert.True(playback.IsShuffle);
        Assert.Equal(RepeatMode.One, playback.RepeatMode);
    }

    [Fact]
    public async Task ClosingTheQueueClearsMetadataAndRejectsPendingArtwork()
    {
        var playback = new Playback();
        var controls = new Controls();
        var sync = new MediaControlsSync(playback, controls, _ => [1]);
        playback.Switch(Song("A"), 15, 120);
        var load = sync.LoadTask;
        playback.Switch(null, 0, 1, playing: false);
        await Task.WhenAll(load, sync.LoadTask);

        Assert.Null(controls.Info);
        Assert.Equal(MediaStatus.Closed, controls.Status);
        Assert.Equal((0d, 1d), controls.Timeline.Last());
    }

    [Fact]
    public async Task LateCoverCannotOverwriteNewInfoAfterReturningToTheSamePath()
    {
        var playback = new Playback();
        var controls = new Controls();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int reads = 0;
        var sync = new MediaControlsSync(playback, controls, path =>
        {
            if (path != "A")
                return null;
            if (Interlocked.Increment(ref reads) == 1)
            {
                started.SetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException();
                return [1];
            }
            return [2];
        });

        playback.Switch(Song("A", "Old"), 1, 60);
        var first = sync.LoadTask;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            playback.Switch(Song("B"), 0, 40);
            await sync.LoadTask;
            playback.Switch(Song("A", "Edited"), 0, 60);
            await sync.LoadTask;
        }
        finally
        {
            release.Set();
            await first;
        }

        Assert.Equal("Edited", controls.Info?.Title);
        Assert.Equal(new byte[] { 2 }, controls.Info?.Cover);
    }

    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(double seconds) => _ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }

    private sealed class Playback : IMediaPlayback
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public event Action<bool>? TimelineUpdated;
        public Track? CurrentTrack { get; private set; }
        public double PositionSeconds { get; private set; }
        public double DurationSeconds { get; private set; } = 1;
        public bool IsPlaying { get; private set; }
        public bool IsShuffle { get; set; }
        public RepeatMode RepeatMode { get; set; }
        public Action? OnNext { get; set; }
        public Action? OnPrevious { get; set; }

        public void Switch(Track? track, double position, double duration, bool playing = true)
        {
            CurrentTrack = track;
            Changed(nameof(CurrentTrack));
            Refresh(position, duration, playing);
        }

        // Tiru urutan notifikasi WinUI, termasuk posisi yang berubah sebelum durasi.
        public void Refresh(double position, double duration, bool playing, bool immediate = true)
        {
            if (PositionSeconds != position)
            {
                PositionSeconds = position;
                Changed(nameof(PositionSeconds));
            }
            if (DurationSeconds != duration)
            {
                DurationSeconds = duration;
                Changed(nameof(DurationSeconds));
            }
            if (IsPlaying != playing)
            {
                IsPlaying = playing;
                Changed(nameof(IsPlaying));
            }
            TimelineUpdated?.Invoke(immediate);
        }

        private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
        public void Next() => OnNext?.Invoke();
        public void Previous() => OnPrevious?.Invoke();
        public void TogglePlayPause() => Refresh(PositionSeconds, DurationSeconds, !IsPlaying);
        public void SeekTo(TimeSpan position) => Refresh(position.TotalSeconds, DurationSeconds, IsPlaying);
    }

    private sealed class Controls : IMediaControls
    {
        public event EventHandler<MediaButton>? ButtonPressed;
        public event EventHandler<TimeSpan>? SeekRequested;
        public event EventHandler<bool>? ShuffleRequested;
        public event EventHandler<RepeatMode>? RepeatRequested;
        public List<(double Position, double Duration)> Timeline { get; } = [];
        public MediaStatus Status { get; private set; }
        public MediaInfo? Info { get; private set; }

        public void Press(MediaButton button) => ButtonPressed?.Invoke(this, button);
        public void Seek(double seconds) => SeekRequested?.Invoke(this, TimeSpan.FromSeconds(seconds));
        public void Shuffle(bool enabled) => ShuffleRequested?.Invoke(this, enabled);
        public void Repeat(RepeatMode mode) => RepeatRequested?.Invoke(this, mode);
        public void SetStatus(MediaStatus status) => Status = status;
        public Task SetInfoAsync(MediaInfo? info)
        {
            Info = info;
            return Task.CompletedTask;
        }
        public void SetTimeline(TimeSpan position, TimeSpan duration) => Timeline.Add((position.TotalSeconds, duration.TotalSeconds));
        public void SetShuffle(bool enabled) { }
        public void SetRepeat(RepeatMode mode) { }
    }
}
