using System;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Helpers;

namespace MusicPlayer.Controls;

/// <summary>Sampul baru sudah terpasang di bawah saat sampul sebelumnya memudar.</summary>
public sealed class FadingCover : Grid
{
    private readonly ImageBrush _current = new() { Stretch = Stretch.UniformToFill };
    private readonly Border _outgoing = new();
    private int _revision;

    public FadingCover()
    {
        IsHitTestVisible = false;
        Background = _current;
        Children.Add(_outgoing);
    }

    public ImageSource? Source
    {
        get => _current.ImageSource;
        set
        {
            var previous = Source;
            if (ReferenceEquals(previous, value))
                return;

            int revision = ++_revision;
            _current.ImageSource = value;
            if (!IsLoaded || !Animations.Enabled || previous is null)
            {
                _outgoing.Background = null;
                return;
            }

            _outgoing.Background = new ImageBrush { ImageSource = previous, Stretch = Stretch.UniformToFill };
            var visual = ElementCompositionPreview.GetElementVisual(_outgoing);
            var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 1);
            fade.InsertKeyFrame(1, 0);
            fade.Duration = TimeSpan.FromMilliseconds(280);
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
}
