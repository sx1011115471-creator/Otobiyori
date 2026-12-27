// BY @YUZUCREATION
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Otobiyori;

internal sealed class FloatingDialogMotion
{
    private readonly Window _dialog;
    private readonly FrameworkElement _surface;
    private readonly UIElement _initialFocus;
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _offset = new();
    private readonly bool _animate;
    private bool _closing;
    private bool _canClose;
    private DoubleAnimation? _animation;

    internal FloatingDialogMotion(Window dialog, Window owner, FrameworkElement surface, UIElement initialFocus,
        bool animate, bool physicalScale)
    {
        _dialog = dialog;
        _surface = surface;
        _initialFocus = initialFocus;
        dialog.Owner = owner;
        dialog.WindowStartupLocation = owner.WindowState == WindowState.Minimized
            ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        if (physicalScale) FixedWindowSize.UsePhysicalScale(dialog, surface, owner);
        _animate = animate && SystemParameters.ClientAreaAnimation;
        PageMotion.SetEnabled(surface, _animate);
        if (_animate)
        {
            surface.Opacity = 0;
            surface.RenderTransformOrigin = new Point(0.5, 0.5);
            surface.RenderTransform = new TransformGroup { Children = { _scale, _offset } };
            _scale.ScaleX = _scale.ScaleY = 0.96;
            _offset.Y = 11;
        }

        dialog.ContentRendered += OnFirstFrameRendered;
        dialog.Closing += OnClosing;
        dialog.Closed += (_, _) => _animation = null;
        dialog.PreviewKeyDown += OnKeyDown;
    }

    internal void Dismiss(bool accepted)
    {
        if (_closing) return;
        _closing = true;
        void Complete()
        {
            _canClose = true;
            _dialog.DialogResult = accepted;
        }
        if (!_animate) { Complete(); return; }

        _surface.IsHitTestVisible = false;
        Animate(0, 0.975, 8, 175, EasingMode.EaseIn, Complete);
    }

    private void OnFirstFrameRendered(object? sender, EventArgs e)
    {
        _dialog.ContentRendered -= OnFirstFrameRendered;
        if (_closing) return;
        _initialFocus.Focus();
        if (_animate) Animate(1, 1, 0, 285, EasingMode.EaseOut);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Escape or Key.Tab)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) Dismiss(false);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_canClose || !_animate || !_dialog.IsVisible || _dialog.Dispatcher.HasShutdownStarted || e.Cancel) return;
        e.Cancel = true;
        Dismiss(false);
    }

    private void Animate(double opacity, double scale, double y, int milliseconds, EasingMode mode, Action? complete = null)
    {
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        var easing = new CubicEase { EasingMode = mode };
        DoubleAnimation Move(double from, double to) => new(from, to, duration) { EasingFunction = easing };
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, Move(_scale.ScaleX, scale));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Move(_scale.ScaleY, scale));
        _offset.BeginAnimation(TranslateTransform.YProperty, Move(_offset.Y, y));

        var fade = Move(_surface.Opacity, opacity);
        _animation = fade;
        fade.Completed += (_, _) =>
        {
            if (_animation != fade) return;
            _animation = null;
            _surface.Opacity = opacity;
            _scale.ScaleX = _scale.ScaleY = scale;
            _offset.Y = y;
            _surface.BeginAnimation(UIElement.OpacityProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _offset.BeginAnimation(TranslateTransform.YProperty, null);
            complete?.Invoke();
        };
        _surface.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
