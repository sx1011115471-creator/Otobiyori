// BY @YUZUCREATION
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Otobiyori;

public static class PageMotion
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(PageMotion), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static void SetEnabled(DependencyObject owner, bool value) => owner.SetValue(EnabledProperty, value);
    public static bool GetEnabled(DependencyObject owner) => (bool)owner.GetValue(EnabledProperty);

    internal static void Fade(FrameworkElement element, bool enabled)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (enabled && SystemParameters.ClientAreaAnimation) Animate(element, UIElement.OpacityProperty, 0.45, 1, 170);
    }

    internal static void Reveal(FrameworkElement element, bool enabled, double distance = 12)
    {
        element.Opacity = 1;
        if (!enabled || !SystemParameters.ClientAreaAnimation) return;

        var offset = new TranslateTransform();
        element.RenderTransform = offset;
        Animate(element, UIElement.OpacityProperty, 0, 1, 210);
        Animate(offset, TranslateTransform.YProperty, distance, 0, 320);
    }

    internal static void PulsePlayButton(Button button, Path glyph, bool enabled)
    {
        if (!enabled || !SystemParameters.ClientAreaAnimation || !button.IsVisible) return;
        button.ApplyTemplate();
        if (button.Template.FindName("ClickRing", button) is Border ring)
        {
            var spread = new ScaleTransform();
            ring.RenderTransform = spread;
            Animate(spread, ScaleTransform.ScaleXProperty, 0.90, 1.65, 340);
            Animate(spread, ScaleTransform.ScaleYProperty, 0.90, 1.65, 340);
            Animate(ring, UIElement.OpacityProperty, 0.74, 0, 340);
        }

        PopGlyph(glyph, enabled: true);
    }

    internal static void PopGlyph(Path glyph, bool enabled)
    {
        if (!enabled || !SystemParameters.ClientAreaAnimation || !glyph.IsVisible) return;
        var rebound = new ScaleTransform();
        glyph.RenderTransformOrigin = new Point(0.5, 0.5);
        glyph.RenderTransform = rebound;
        var pop = new DoubleAnimation(0.68, 1, TimeSpan.FromMilliseconds(235))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.90 },
            FillBehavior = FillBehavior.Stop,
        };
        rebound.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        rebound.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private static void Animate(IAnimatable target, DependencyProperty property, double from, double to, int milliseconds)
    {
        target.BeginAnimation(property, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        });
    }

    internal static void Unfold(FrameworkElement element)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.20, 1, TimeSpan.FromMilliseconds(255))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        });
        element.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return;
            var frame = new Rect(element.RenderSize);
            var crop = new RectangleGeometry(frame);
            element.Clip = crop;
            var open = new RectAnimation(new Rect(0, 0, frame.Width, frame.Height * 0.70), frame, TimeSpan.FromMilliseconds(290))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            open.Completed += (_, _) =>
            {
                if (ReferenceEquals(element.Clip, crop)) element.ClearValue(UIElement.ClipProperty);
            };
            crop.BeginAnimation(RectangleGeometry.RectProperty, open);
        });
    }

    internal static void SlideTo(TranslateTransform marker, double destination)
    {
        var position = marker.Y;
        marker.BeginAnimation(TranslateTransform.YProperty, null);
        marker.Y = destination;
        if (!SystemParameters.ClientAreaAnimation) return;
        marker.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(position, destination, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop,
            });
    }

    internal static void MorphFrom(FrameworkElement element, Rect previous, Rect destination)
    {
        var offset = previous.TopLeft - destination.TopLeft;
        if (element.HorizontalAlignment == HorizontalAlignment.Center) offset.X += (previous.Width - destination.Width) / 2;
        if (element.VerticalAlignment == VerticalAlignment.Center) offset.Y += (previous.Height - destination.Height) / 2;
        var translate = new TranslateTransform(offset.X, offset.Y);
        element.RenderTransform = translate;
        element.Width = previous.Width;
        element.Height = previous.Height;
        var duration = TimeSpan.FromMilliseconds(390);
        var easing = new CubicEase { EasingMode = EasingMode.EaseInOut };
        DoubleAnimation AnimateSizeOrOffset(double from, double to) => new(from, to, duration) { EasingFunction = easing };
        var vertical = AnimateSizeOrOffset(offset.Y, 0);
        vertical.Completed += (_, _) =>
        {
            if (!ReferenceEquals(element.RenderTransform, translate)) return;
            element.Width = destination.Width;
            element.Height = destination.Height;
            element.BeginAnimation(FrameworkElement.WidthProperty, null);
            element.BeginAnimation(FrameworkElement.HeightProperty, null);
            element.RenderTransform = Transform.Identity;
        };
        element.BeginAnimation(FrameworkElement.WidthProperty, AnimateSizeOrOffset(previous.Width, destination.Width));
        element.BeginAnimation(FrameworkElement.HeightProperty, AnimateSizeOrOffset(previous.Height, destination.Height));
        translate.BeginAnimation(TranslateTransform.XProperty, AnimateSizeOrOffset(offset.X, 0));
        translate.BeginAnimation(TranslateTransform.YProperty, vertical);
    }
}
