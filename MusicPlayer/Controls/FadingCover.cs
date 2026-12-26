using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Helpers;

namespace MusicPlayer.Controls;

/// <summary>Sampul baru sudah terpasang di bawah saat sampul sebelumnya memudar.</summary>
public sealed class FadingCover : Grid
{
    private readonly Border _current = new();
    private readonly Border _outgoing = new();
    private int _revision;

    // Latar layar penuh memakai sampul yang sama, tetapi dua lapisannya dicerminkan.
    public Transform? ImageTransform { get; set; }
    public double TransitionMilliseconds { get; set; } = 280;

    public FadingCover()
    {
        IsHitTestVisible = false;
        Children.Add(_current);
        Children.Add(_outgoing);
        Unloaded += (_, _) =>
        {
            ++_revision;
            _outgoing.Background = null;
        };
    }

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(FadingCover),
        new PropertyMetadata(null, (sender, args) => ((FadingCover)sender).ShowCover((ImageSource?)args.NewValue)));

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private void ShowCover(ImageSource? value)
    {
        int revision = ++_revision;
        var previous = _current.Background;
        _current.Background = value is null ? null : new ImageBrush
        {
            ImageSource = value,
            Stretch = Stretch.UniformToFill,
            RelativeTransform = ImageTransform,
        };
        _outgoing.Background = null;
        if (!IsLoaded)
            return;

        var currentVisual = ElementCompositionPreview.GetElementVisual(_current);
        currentVisual.StopAnimation("Opacity");
        currentVisual.Opacity = 1;
        if (!Animations.Enabled)
            return;
        if (previous is null)
        {
            Animations.FadeIn(_current, TransitionMilliseconds);
            return;
        }

        // Selalu sisakan satu lapisan penuh di bawah, termasuk saat warna latar berubah.
        _outgoing.Background = previous;
        var visual = ElementCompositionPreview.GetElementVisual(_outgoing);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 1);
        fade.InsertKeyFrame(1, 0, visual.Compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.32f, 0), new Vector2(0.2f, 1)));
        fade.Duration = TimeSpan.FromMilliseconds(TransitionMilliseconds);
        var batch = visual.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            // Skip beruntun: transisi lama tidak boleh menghapus sampul transisi terbaru.
            if (revision == _revision)
                _outgoing.Background = null;
        };
        visual.StartAnimation("Opacity", fade);
        batch.End();
    }
}
