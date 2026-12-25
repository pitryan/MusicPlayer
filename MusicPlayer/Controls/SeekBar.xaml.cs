using System;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MusicPlayer.Helpers;
using MusicPlayer.Services;

namespace MusicPlayer.Controls;

public sealed partial class SeekBar : UserControl
{
    public PlaybackService Playback => App.Playback;

    public SeekBar()
    {
        InitializeComponent();
        Unloaded += (_, _) => Highlight(false);
    }

    private void ShowPreview(object sender, PointerRoutedEventArgs e)
    {
        MovePreview(sender, e);
        Highlight(Playback.CurrentTrack is not null);
    }

    private void MovePreview(object sender, PointerRoutedEventArgs e)
    {
        double x = e.GetCurrentPoint(Surface).Position.X;
        double offset = Math.Clamp(x - Preview.Width / 2, 0, Math.Max(0, Surface.ActualWidth - Preview.Width));
        // WinUI tidak mengizinkan RenderTransform dan OpacityTransition pada elemen yang sama.
        Preview.Translation = new Vector3((float)offset, 0, 0);
    }

    private void HidePreview(object sender, PointerRoutedEventArgs e) => Highlight(false);

    private void Highlight(bool active)
    {
        bool animate = IsLoaded && Animations.Enabled;
        var duration = TimeSpan.FromMilliseconds(140);
        Preview.OpacityTransition = animate ? new ScalarTransition { Duration = duration } : null;
        Progress.ScaleTransition = animate ? new Vector3Transition { Duration = duration } : null;
        Progress.CenterPoint = new Vector3(Progress.ActualSize / 2, 0);
        Progress.Scale = active ? new Vector3(1, 1.65f, 1) : Vector3.One;
        Preview.Opacity = active ? 1 : 0;
    }

    private void Seek(object sender, PointerRoutedEventArgs e)
    {
        if (Surface.ActualWidth > 0)
            Playback.SeekToFraction(e.GetCurrentPoint(Surface).Position.X / Surface.ActualWidth);
    }
}
