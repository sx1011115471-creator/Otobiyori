// BY @YUZUCREATION
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Otobiyori;

public sealed class PlayingLevelMark : Grid
{
    private readonly ScaleTransform[] _bars = [new(1, 0.42), new(1, 0.72), new(1, 0.55)];

    public PlayingLevelMark()
    {
        var color = new SolidColorBrush(Color.FromRgb(242, 168, 193));
        color.Freeze();
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var scale in _bars)
        {
            panel.Children.Add(new Rectangle
            {
                Width = 3,
                Height = 15,
                RadiusX = 1,
                RadiusY = 1,
                Margin = new Thickness(0, 0, 2, 0),
                RenderTransformOrigin = new Point(0.5, 1),
                RenderTransform = scale,
                Fill = color,
            });
        }
        Children.Add(panel);
        IsVisibleChanged += (_, _) => UpdateMotion();
        Loaded += (_, _) => UpdateMotion();
        Unloaded += (_, _) => StopMotion();
    }

    private void UpdateMotion()
    {
        StopMotion();
        if (!IsVisible || !SystemParameters.ClientAreaAnimation) return;
        Animate(_bars[0], 620, 0.32, 0.76, 0.48, 0.87);
        Animate(_bars[1], 750, 0.79, 0.43, 1, 0.63);
        Animate(_bars[2], 540, 0.51, 0.88, 0.38, 0.67);
    }

    private void StopMotion()
    {
        foreach (var bar in _bars) bar.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    private static void Animate(ScaleTransform bar, int milliseconds, double first, double second, double third, double fourth)
    {
        var animation = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        var values = new[] { first, second, third, fourth, first };
        for (var index = 0; index < values.Length; index++)
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(values[index],
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds * index / 4d))));
        bar.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }
}
