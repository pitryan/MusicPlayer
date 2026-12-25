using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace MusicPlayer.Helpers;

/// <summary>
/// Animasi kecil yang dipakai di seluruh aplikasi, lewat Composition (berjalan di thread komposisi, jadi tetap halus
/// walaupun UI thread sedang sibuk). Interaksi tombol memakai kurva yang cepat di awal lalu melambat,
/// seperti Apple Music. Elemen yang dianimasikan di sini tidak boleh memakai properti Opacity/Scale XAML yang
/// dianimasikan juga (misalnya OpacityTransition), supaya keduanya tidak saling menimpa.
/// </summary>
public static class Animations
{
    private static readonly UISettings Settings = new();

    /// <summary>
    /// Pengaturan Windows "Animation effects" (Accessibility → Visual effects). Kalau dimatikan, animasi yang besar atau
    /// terus bergerak (cover yang terbang, latar layar penuh) tidak dijalankan.
    /// </summary>
    public static bool Enabled => Settings.AnimationsEnabled;

    /// <summary>Transisi halaman "masuk ke dalam": membuka album, artis, playlist, subfolder, editor.</summary>
    public static NavigationTransitionInfo DrillIn => new DrillInNavigationTransitionInfo();

    private static CompositionEasingFunction Ease(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.0f), new Vector2(0.0f, 1.0f));

    private static Visual VisualOf(UIElement element) => ElementCompositionPreview.GetElementVisual(element);

    /// <summary>Panel ringan: WinUI mengurus kedua arah tanpa menunda perubahan layout atau input.</summary>
    public static void AttachVisibilityFade(params UIElement[] elements)
    {
        if (!Enabled)
            return;

        foreach (var element in elements)
        {
            var compositor = VisualOf(element).Compositor;
            var show = Fade(compositor, 160);
            show.Target = "Opacity";
            var hide = compositor.CreateScalarKeyFrameAnimation();
            hide.Target = "Opacity";
            hide.InsertKeyFrame(1, 0, compositor.CreateLinearEasingFunction());
            hide.Duration = TimeSpan.FromMilliseconds(120);
            ElementCompositionPreview.SetImplicitShowAnimation(element, show);
            ElementCompositionPreview.SetImplicitHideAnimation(element, hide);
        }
    }

    /// <summary>Muncul dari transparan, untuk isi yang baru berganti (misalnya cover dan judul saat lagu berganti).</summary>
    public static void FadeIn(UIElement element, double milliseconds = 300)
    {
        if (!Enabled)
            return;
        var visual = VisualOf(element);
        visual.StartAnimation("Opacity", Fade(visual.Compositor, milliseconds));
    }

    /// <summary>Masuk sambil bergeser dari (fromX, fromY) piksel dan memudar, untuk panel yang baru dibuka.</summary>
    public static void SlideIn(UIElement element, float fromX, float fromY, double milliseconds = 280)
    {
        if (!Enabled)
            return;
        MoveFrom(element, fromX, fromY, milliseconds);
        FadeIn(element, milliseconds);
    }

    /// <summary>Geser dari posisi lama ke posisi yang sudah ditetapkan layout.</summary>
    public static void MoveFrom(UIElement element, float fromX, float fromY, double milliseconds)
    {
        if (!Enabled)
            return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = VisualOf(element);
        var compositor = visual.Compositor;

        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0f, new Vector3(fromX, fromY, 0));
        move.InsertKeyFrame(1f, Vector3.Zero, Ease(compositor));
        move.Duration = TimeSpan.FromMilliseconds(milliseconds);

        visual.StartAnimation("Translation", move);
    }

    /// <summary>
    /// Membesar sedikit saat kursor di atasnya, dan kembali saat kursor pergi. Untuk kotak album, artis, playlist,
    /// dan genre; dipanggil dari PointerEntered dan PointerExited.
    /// </summary>
    public static void Hover(UIElement element, bool hovering)
    {
        if (hovering)
            _hovered = element;
        else if (ReferenceEquals(_hovered, element))
            _hovered = null;

        ScaleTo(element, hovering ? 1.025f : 1f, 180);
    }

    // Animasikan isi, bukan tombolnya. Area klik dan posisi fokus keyboard tetap stabil.
    public static void AttachButtonFeedback(params ButtonBase[] buttons)
    {
        foreach (var button in buttons)
        {
            button.RegisterPropertyChangedCallback(ButtonBase.IsPointerOverProperty, UpdateButton);
            button.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, UpdateButton);
            button.RegisterPropertyChangedCallback(Control.IsEnabledProperty, UpdateButton);
        }
    }

    private static void UpdateButton(DependencyObject sender, DependencyProperty property)
    {
        if (sender is not ButtonBase { Content: UIElement icon } button)
            return;

        bool down = button.IsEnabled && button.IsPressed;
        bool over = button.IsEnabled && button.IsPointerOver;
        ScaleTo(icon, down ? 0.89f : over ? 1.08f : 1f, down ? 85 : 160);
    }

    private static void ScaleTo(UIElement element, float factor, int milliseconds)
    {
        var visual = VisualOf(element);
        if (!Enabled)
        {
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
            return;
        }

        visual.CenterPoint = new Vector3(element.ActualSize / 2, 0);
        var scale = visual.Compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(1f, new Vector3(factor, factor, 1f), Ease(visual.Compositor));
        scale.Duration = TimeSpan.FromMilliseconds(milliseconds);
        visual.StartAnimation("Scale", scale);
    }

    /// <summary>Geser singkat searah ikon Previous atau Next, lalu kembali.</summary>
    public static void Nudge(UIElement icon, float distance)
    {
        if (!Enabled)
            return;
        ElementCompositionPreview.SetIsTranslationEnabled(icon, true);
        var visual = VisualOf(icon);
        var move = visual.Compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0.36f, new Vector3(distance, 0, 0), Ease(visual.Compositor));
        move.InsertKeyFrame(1f, Vector3.Zero, Ease(visual.Compositor));
        move.Duration = TimeSpan.FromMilliseconds(230);
        visual.StartAnimation("Translation", move);
    }

    // Kotak yang sedang membesar karena kursor di atasnya (lihat Hover dan ResetHover)
    private static UIElement? _hovered;

    /// <summary>
    /// Halaman ditinggalkan selagi kursor di atas sebuah kotak (biasanya kotak yang baru diklik): kotak itu tidak pernah
    /// mendapat PointerExited, jadi tetap membesar dan tersorot saat halamannya dibuka lagi dari cache (Back). Ukurannya dan
    /// sorotan GridViewItem atau tombolnya dikembalikan sekarang. Dipanggil setiap kali halaman berganti.
    /// </summary>
    public static void ResetHover()
    {
        if (_hovered is not { } element)
            return;
        _hovered = null;

        var visual = VisualOf(element);
        visual.StopAnimation("Scale");
        visual.Scale = Vector3.One;

        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is SelectorItem or ButtonBase)
            {
                VisualStateManager.GoToState((Control)parent, "Normal", false);
                break;
            }
        }
    }

    /// <summary>Denyut singkat pada ikon yang baru aktif.</summary>
    public static void Pop(UIElement element)
    {
        if (!Enabled)
            return;
        var visual = VisualOf(element);
        var compositor = visual.Compositor;
        visual.CenterPoint = new Vector3(element.ActualSize / 2, 0);

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, new Vector3(0.82f, 0.82f, 1f));
        scale.InsertKeyFrame(0.6f, new Vector3(1.06f, 1.06f, 1f), Ease(compositor));
        scale.InsertKeyFrame(1f, Vector3.One, Ease(compositor));
        scale.Duration = TimeSpan.FromMilliseconds(260);
        visual.StartAnimation("Scale", scale);
    }

    /// <summary>
    /// Berputar terus dengan kecepatan tetap, satu putaran setiap <paramref name="period"/>, mengelilingi
    /// <paramref name="pivot"/> (piksel, dari kiri atas elemen). Untuk latar layar penuh. Kalau animasi Windows dimatikan,
    /// elemen hanya diputar ke sudut awalnya. Dipanggil lagi dengan pivot baru saat ukurannya berubah.
    /// </summary>
    public static void Spin(UIElement element, Vector2 pivot, float startDegrees, bool clockwise, TimeSpan period)
    {
        var visual = VisualOf(element);
        visual.CenterPoint = new Vector3(pivot, 0);
        if (!Enabled)
        {
            visual.StopAnimation("RotationAngleInDegrees");
            visual.RotationAngleInDegrees = startDegrees;
            return;
        }

        var compositor = visual.Compositor;
        var spin = compositor.CreateScalarKeyFrameAnimation();
        spin.InsertKeyFrame(0f, startDegrees);
        spin.InsertKeyFrame(1f, startDegrees + (clockwise ? 360f : -360f), compositor.CreateLinearEasingFunction());
        spin.Duration = period;
        spin.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("RotationAngleInDegrees", spin);
    }

    private static ScalarKeyFrameAnimation Fade(Compositor compositor, double milliseconds)
    {
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, Ease(compositor));
        fade.Duration = TimeSpan.FromMilliseconds(milliseconds);
        return fade;
    }
}
