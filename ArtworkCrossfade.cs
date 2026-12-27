// BY @YUZUCREATION
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Otobiyori;

internal enum ArtworkMotion { Fade, Sleeve, Record }

public sealed class ArtworkCrossfade : Grid
{
    private ContentPresenter? _current;

    public DataTemplate? LayerTemplate { get; set; }
    internal ImageSource? Image { get; private set; }

    public ArtworkCrossfade() => IsVisibleChanged += (_, _) =>
    {
        if (!IsVisible && _current is { } layer) Finish(layer);
    };

    internal void Show(ImageSource? image, bool animate, ArtworkMotion motion = ArtworkMotion.Fade, int milliseconds = 460)
    {
        if (_current is not null && ReferenceEquals(Image, image)) return;

        Image = image;
        var layer = new ContentPresenter
        {
            Content = new ArtworkLayer(image),
            ContentTemplate = LayerTemplate,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        var blend = _current is not null && animate && IsVisible && SystemParameters.ClientAreaAnimation;
        layer.Opacity = blend ? 0 : 1;
        _current = layer;
        Children.Add(layer);
        if (!blend)
        {
            Finish(layer);
            return;
        }

        var duration = TimeSpan.FromMilliseconds(milliseconds);
        if (motion == ArtworkMotion.Record)
        {
            const double startAngle = -380;
            var spin = new RotateTransform(startAngle);
            layer.RenderTransform = spin;
            spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(startAngle, 0, duration)
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
        }
        else if (motion == ArtworkMotion.Sleeve)
        {
            var push = new TranslateTransform(14, 5);
            var scale = new ScaleTransform(1.035, 1.035);
            layer.RenderTransform = new TransformGroup { Children = { scale, push } };
            push.BeginAnimation(TranslateTransform.XProperty, Arrive(14, 0, duration));
            push.BeginAnimation(TranslateTransform.YProperty, Arrive(5, 0, duration));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Arrive(1.035, 1, duration));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Arrive(1.035, 1, duration));
        }

        // Every finished layer replaces only the layers underneath it. A newer fade can still be in progress.
        var fade = new DoubleAnimation(0, 1, duration)
        {
            EasingFunction = new SineEase { EasingMode = motion == ArtworkMotion.Record ? EasingMode.EaseOut : EasingMode.EaseInOut },
        };
        fade.Completed += (_, _) => Finish(layer);
        layer.BeginAnimation(OpacityProperty, fade);
    }

    private void Finish(ContentPresenter layer)
    {
        var index = Children.IndexOf(layer);
        if (index < 0) return;

        layer.Opacity = 1;
        layer.BeginAnimation(OpacityProperty, null);
        layer.RenderTransform = Transform.Identity;
        if (index > 0) Children.RemoveRange(0, index);
    }

    private static DoubleAnimation Arrive(double start, double finish, TimeSpan duration) => new(start, finish, duration)
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
    };

    private sealed record ArtworkLayer(ImageSource? Image);
}
