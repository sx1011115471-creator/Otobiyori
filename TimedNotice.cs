// BY @YUZUCREATION
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Otobiyori;

internal sealed class TimedNotice
{
    private readonly FrameworkElement _panel;
    private readonly TextBlock _text;
    private readonly TranslateTransform _offset = new();
    private readonly DispatcherTimer _timeout = new() { Interval = TimeSpan.FromSeconds(3) };
    private DoubleAnimation? _transition;
    private bool _animate;

    internal TimedNotice(FrameworkElement panel, TextBlock text)
    {
        _panel = panel;
        _text = text;
        _panel.RenderTransform = _offset;
        _timeout.Tick += (_, _) => Dismiss();
    }

    internal void Show(string message, bool animate)
    {
        _timeout.Stop();
        _animate = animate && SystemParameters.ClientAreaAnimation;
        if (_panel.Visibility != Visibility.Visible)
        {
            _panel.Opacity = 0;
            _offset.Y = 9;
        }
        _text.Text = message;
        _panel.Visibility = Visibility.Visible;
        if (_animate) Move(1, 0, 235, EasingMode.EaseOut);
        else Set(1, 0);
        _timeout.Start();
    }

    internal void Hide()
    {
        _timeout.Stop();
        _panel.Visibility = Visibility.Collapsed;
        Set(0, 9);
    }

    private void Dismiss()
    {
        _timeout.Stop();
        if (_animate && _panel.IsVisible) Move(0, 9, 195, EasingMode.EaseIn);
        else Hide();
    }

    private void Move(double opacity, double offset, int milliseconds, EasingMode easing)
    {
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        var ease = new CubicEase { EasingMode = easing };
        var fade = new DoubleAnimation(_panel.Opacity, opacity, duration) { EasingFunction = ease };
        _transition = fade;
        fade.Completed += (_, _) =>
        {
            if (_transition != fade) return;
            if (opacity == 0) Hide();
            else Set(opacity, offset);
        };
        _offset.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(_offset.Y, offset, duration) { EasingFunction = ease });
        _panel.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void Set(double opacity, double offset)
    {
        _transition = null;
        _panel.Opacity = opacity;
        _offset.Y = offset;
        _panel.BeginAnimation(UIElement.OpacityProperty, null);
        _offset.BeginAnimation(TranslateTransform.YProperty, null);
    }
}
