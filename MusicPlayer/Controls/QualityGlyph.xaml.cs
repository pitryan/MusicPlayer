using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MusicPlayer.Controls;

/// <summary>Ikon yang sama untuk kualitas album, lagu yang diputar, dan detail sumber.</summary>
public sealed partial class QualityGlyph : UserControl
{
    public QualityGlyph() => InitializeComponent();

    public bool IsLossy
    {
        get => Bars.Visibility == Visibility.Visible;
        set
        {
            Bars.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Wave.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
