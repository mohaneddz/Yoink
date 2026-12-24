using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Yoink.Presentation.Views.Shared;

public partial class SkeletonRowsView : UserControl
{
    private static readonly DoubleAnimation Pulse = CreatePulse();

    public SkeletonRowsView()
    {
        InitializeComponent();
        // Pages stay alive while hidden, so an animation that never stopped would keep using CPU.
        IsVisibleChanged += (_, _) => Rows.BeginAnimation(OpacityProperty, IsVisible ? Pulse : null);
    }

    private static DoubleAnimation CreatePulse()
    {
        var pulse = new DoubleAnimation(0.45, 1, TimeSpan.FromSeconds(0.8))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        };
        pulse.Freeze();
        return pulse;
    }
}
