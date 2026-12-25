using System;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MusicPlayer.Controls;

/// <summary>
/// Dua anak: sampul persegi dan detail album/playlist. Ukur dari lebar daftar yang tersisa
/// setelah sidebar dan panel lirik, supaya tombol tetap muat saat panel dibuka.
/// </summary>
public sealed class CollectionHeaderPanel : Panel
{
    public const int MaxCover = 288;

    private static (double Cover, double Gap, bool Stacked) Layout(double width)
    {
        if (width < 520)
            return (Math.Min(width, 200), 20, true);

        double cover = Math.Clamp(Math.Round(width * 0.22), 184, MaxCover);
        return (cover, width < 840 ? 24 : 32, false);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 960;
        var (cover, gap, stacked) = Layout(width);
        Children[0].Measure(new Size(cover, cover));
        Children[1].Measure(new Size(stacked ? width : width - cover - gap, double.PositiveInfinity));
        double details = Children[1].DesiredSize.Height;
        return new Size(width, stacked ? cover + gap + details : Math.Max(cover, details));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = finalSize.Width;
        var (cover, gap, stacked) = Layout(width);
        Children[0].Arrange(new Rect(stacked ? (width - cover) / 2 : 0, 0, cover, cover));
        double x = stacked ? 0 : cover + gap;
        double y = stacked ? cover + gap : 0;
        Children[1].Arrange(new Rect(x, y, width - x, Math.Max(0, finalSize.Height - y)));
        return finalSize;
    }
}
