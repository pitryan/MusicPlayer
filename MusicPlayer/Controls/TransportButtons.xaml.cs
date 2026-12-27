using System;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MusicPlayer.Helpers;
using MusicPlayer.Services;

namespace MusicPlayer.Controls;

/// <summary>Tombol Previous, Play/Pause, dan Next dengan ukuran ikon sesuai jendela.</summary>
public sealed partial class TransportButtons : UserControl
{
    public TransportButtons()
    {
        InitializeComponent();
        Animations.AttachButtonFeedback(PreviousButton, PlayPauseButton, NextButton);
        // Hanya mendengarkan selama tampil: kontrol di MiniPlayer dan layar penuh ikut dibuang bersama jendelanya
        Loaded += (_, _) =>
        {
            Playback.PropertyChanged += Playback_PropertyChanged;
            // MiniPlayer dan layar penuh bisa dibuka saat lagu sedang diputar
            UpdatePlayPause(animate: false);
            StartupProfile.TransportLoaded();
        };
        Unloaded += (_, _) => Playback.PropertyChanged -= Playback_PropertyChanged;
    }

    public double IconSize { get; set; } = 26;
    public double PlaySize => IconSize + (IconSize <= 20 ? 2 : 4);

    private PlaybackService Playback => App.Playback;

    // Transisi juga berlaku saat pemutaran diubah lewat keyboard atau tombol media.
    private void Playback_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackService.IsPlaying))
            UpdatePlayPause(animate: Animations.Enabled);
    }

    private void UpdatePlayPause(bool animate)
    {
        bool playing = Playback.IsPlaying;
        string action = playing ? "Pause" : "Play";
        AutomationProperties.SetName(PlayPauseButton, action);
        ToolTipService.SetToolTip(PlayPauseButton, action);
        if (animate)
        {
            // WinUI tidak mengizinkan animasi Composition pada ikon dengan OpacityTransition.
            // Skala di Grid juga terpisah dari efek hover dan tekan di Viewbox.
            PlayIcon.OpacityTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
            PauseIcon.OpacityTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
            Animations.Pop(PlayPauseGlyph);
        }
        else
        {
            PlayIcon.OpacityTransition = null;
            PauseIcon.OpacityTransition = null;
        }
        PlayIcon.Opacity = playing ? 0 : 1;
        PauseIcon.Opacity = playing ? 1 : 0;
    }

    private void Previous_Click(object sender, RoutedEventArgs e)
    {
        Animations.Nudge(PreviousIcon, -2);
        Playback.Previous();
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => Playback.TogglePlayPause();

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        Animations.Nudge(NextIcon, 2);
        Playback.Next();
    }
}
