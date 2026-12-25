using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using MusicPlayer.Helpers;
using Windows.Foundation;

namespace MusicPlayer.Controls;

/// <summary>
/// Teks satu baris seperti di LCD Apple Music: kalau muat, tampil di tengah; kalau terlalu panjang,
/// diam sebentar, bergeser perlahan sampai ujungnya terlihat, diam lagi, lalu kembali ke awal.
/// </summary>
public sealed partial class MarqueeText : UserControl
{
    private const double PixelsPerSecond = 30;
    private const double PauseAtStartSeconds = 2.0;
    private const double PauseAtEndSeconds = 1.5;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(MarqueeText), new PropertyMetadata("", OnTextChanged));

    private Visual? _scrollVisual;
    private bool _hovered;

    /// <summary>Ulangi teks panjang ke kiri terus-menerus. Saat disorot, tampilkan awal teks.</summary>
    public bool LoopOnIdle { get; set; }

    public MarqueeText()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            // Jeda kosong di antara dua salinan teks juga harus menerima pointer.
            if (LoopOnIdle)
                Root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            _hovered = false;
            StopScrolling();
        };
        PointerEntered += (_, _) => SetHovered(true);
        PointerExited += (_, _) => SetHovered(false);
    }

    private void SetHovered(bool hovered)
    {
        if (!LoopOnIdle || hovered == _hovered)
            return;
        _hovered = hovered;
        Refresh();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var control = (MarqueeText)sender;
        control.Label.Text = e.NewValue as string ?? "";
        control.Refresh();
        if (control.IsLoaded && control.Label.Text.Length > 0)
            Animations.SlideIn(control, 0, 4, 200);
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e) => Refresh();

    /// <summary>Ukur ulang teks, lalu putuskan: tampil di tengah atau perlu digeser.</summary>
    private void Refresh()
    {
        Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double textWidth = Label.DesiredSize.Width;
        double textHeight = Label.DesiredSize.Height;
        double available = Root.ActualWidth;

        // Canvas tidak punya tinggi sendiri, jadi tingginya disamakan dengan teks.
        // Clip memotong teks yang keluar dari area kontrol.
        Root.Height = textHeight;
        Root.Clip = new RectangleGeometry { Rect = new Rect(0, 0, Math.Max(0, available), textHeight) };

        StopScrolling();
        bool overflow = available > 0 && textWidth > available;
        bool scroll = overflow && IsLoaded && !_hovered && Animations.Enabled;
        ToolTipService.SetToolTip(this, overflow ? Label.Text : null);
        Canvas.SetLeft(Strip, Math.Max(0, (available - textWidth) / 2));
        RepeatLabel.Visibility = scroll && LoopOnIdle ? Visibility.Visible : Visibility.Collapsed;
        if (scroll)
            StartScrolling(LoopOnIdle ? textWidth + Strip.Spacing : textWidth - available);
    }

    private void StartScrolling(double distance)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(Strip, true);
        _scrollVisual = ElementCompositionPreview.GetElementVisual(Strip);
        var compositor = _scrollVisual.Compositor;
        var left = new Vector3(-(float)distance, 0, 0);
        var scroll = compositor.CreateVector3KeyFrameAnimation();
        scroll.InsertKeyFrame(0, Vector3.Zero);
        if (LoopOnIdle)
        {
            // Salinan kedua tepat menggantikan yang pertama di ujung setiap putaran.
            scroll.DelayTime = TimeSpan.FromSeconds(1.2);
            scroll.InsertKeyFrame(1, left, compositor.CreateLinearEasingFunction());
            scroll.Duration = TimeSpan.FromSeconds(distance / PixelsPerSecond);
        }
        else
        {
            double end = PauseAtStartSeconds + distance / PixelsPerSecond;
            double back = end + PauseAtEndSeconds;
            double cycle = back + Math.Clamp(distance / 320, 0.35, 1.2);
            scroll.InsertKeyFrame((float)(PauseAtStartSeconds / cycle), Vector3.Zero);
            scroll.InsertKeyFrame((float)(end / cycle), left, compositor.CreateLinearEasingFunction());
            scroll.InsertKeyFrame((float)(back / cycle), left);
            scroll.InsertKeyFrame(1, Vector3.Zero,
                compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0), new Vector2(0.2f, 1)));
            scroll.Duration = TimeSpan.FromSeconds(cycle);
        }
        scroll.IterationBehavior = AnimationIterationBehavior.Forever;
        _scrollVisual.StartAnimation("Translation", scroll);
    }

    private void StopScrolling()
    {
        if (_scrollVisual is null)
            return;
        _scrollVisual.StopAnimation("Translation");
        _scrollVisual.Properties.InsertVector3("Translation", Vector3.Zero);
        _scrollVisual = null;
    }
}
