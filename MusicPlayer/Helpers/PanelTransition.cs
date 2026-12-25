using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace MusicPlayer.Helpers;

/// <summary>Satu tempat untuk dua panel bergantian. Layout lama tetap utuh sampai panel keluar.</summary>
internal sealed class PanelTransition(float x, float y, int enterMilliseconds)
{
    private Action? _pending;

    public void Switch(FrameworkElement first, FrameworkElement second, FrameworkElement? target, Action updateLayout)
    {
        var current = first.Visibility == Visibility.Visible ? first :
            second.Visibility == Visibility.Visible ? second : null;

        void Apply()
        {
            first.Visibility = target == first ? Visibility.Visible : Visibility.Collapsed;
            second.Visibility = target == second ? Visibility.Visible : Visibility.Collapsed;
            updateLayout();
            if (target != null)
                Animations.SlideIn(target, x, y, enterMilliseconds);
        }

        // Klik beruntun atau hasil pencarian lirik: terapkan hanya tujuan terakhir.
        if (_pending != null)
        {
            _pending = Apply;
            return;
        }
        if (current == target)
        {
            updateLayout();
            return;
        }
        if (current is not { IsLoaded: true } || !Animations.Enabled)
        {
            Apply();
            return;
        }

        _pending = Apply;
        current.IsHitTestVisible = false;
        ElementCompositionPreview.SetIsTranslationEnabled(current, true);
        var visual = ElementCompositionPreview.GetElementVisual(current);
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0), new Vector2(1, 1));
        var fade = compositor.CreateScalarKeyFrameAnimation();
        var move = compositor.CreateVector3KeyFrameAnimation();
        // Tanpa keyframe awal, gerakan berlanjut dari posisi terakhir selama transisi masuk.
        fade.InsertKeyFrame(1, 0, ease);
        move.InsertKeyFrame(1, new Vector3(x, y, 0), ease);
        fade.Duration = move.Duration = TimeSpan.FromMilliseconds(150);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            if (_pending is not { } apply)
                return;
            _pending = null;
            current.IsHitTestVisible = true;
            visual.Opacity = 1;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            apply();
        };
        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", move);
        batch.End();
    }

    // Jangan menyentuh visual atau mengaktifkan lirik setelah jendela ditutup.
    public void Cancel() => _pending = null;
}
