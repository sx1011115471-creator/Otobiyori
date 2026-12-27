// BY @YUZUCREATION
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Otobiyori;

public sealed class LinearScrollViewer : ScrollViewer
{
    private LinearScrollMotion? _motion;

    public LinearScrollViewer()
    {
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopMotion(); };
    }

    internal void ResetToTop()
    {
        StopMotion();
        ScrollToTop();
    }

    internal void StopMotion() => _motion?.Stop();

    internal void MoveTo(double offset)
    {
        var motion = MotionFor(this);
        SelectMotion(motion);
        motion.MoveTo(offset);
    }

    internal void Reveal(FrameworkElement item)
    {
        if (!IsVisible || ScrollableHeight <= 0) return;

        var top = item.TranslatePoint(new Point(), this).Y;
        var bottom = top + item.ActualHeight;
        if (top < 0) MoveTo(VerticalOffset + top);
        else if (bottom > ViewportHeight) MoveTo(VerticalOffset + bottom - ViewportHeight);
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        var hasScrollableContent = false;
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = ParentOf(element))
        {
            if (element is ScrollViewer { ScrollableHeight: > 0 } scroll && UsesPixelOffsets(scroll))
            {
                hasScrollableContent = true;
                var motion = MotionFor(scroll);
                if (motion.TryWheel(e.Delta))
                {
                    SelectMotion(motion);
                    e.Handled = true;
                    return;
                }
            }
            if (element == this) break;
        }
        if (hasScrollableContent) e.Handled = true;
        else base.OnPreviewMouseWheel(e);
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        StopMotion();
        base.OnPreviewMouseDown(e);
    }

    private LinearScrollMotion MotionFor(ScrollViewer viewer) =>
        _motion?.Viewer == viewer ? _motion : new LinearScrollMotion(viewer);

    private void SelectMotion(LinearScrollMotion motion)
    {
        if (motion == _motion) return;
        StopMotion();
        _motion = motion;
    }

    private static bool UsesPixelOffsets(ScrollViewer viewer) => !viewer.CanContentScroll ||
        viewer.TemplatedParent is ItemsControl items && VirtualizingPanel.GetScrollUnit(items) == ScrollUnit.Pixel;

    private static DependencyObject? ParentOf(DependencyObject element) => element is Visual or Visual3D
        ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
}

internal sealed class LinearScrollMotion(ScrollViewer viewer)
{
    private bool _running;
    private Window? _window;
    private TimeSpan? _startTime;
    private TimeSpan? _previousFrame;
    private double _from;
    private double _target;
    private double _lastOffset;
    internal ScrollViewer Viewer { get; } = viewer;

    internal bool TryWheel(int delta)
    {
        var step = SystemParameters.WheelScrollLines switch
        {
            -1 => Viewer.ViewportHeight,
            > 0 and var lines => lines * 23d,
            _ => 0,
        };
        var from = Math.Clamp(_running ? _target : Viewer.VerticalOffset, 0, Viewer.ScrollableHeight);
        var to = Math.Clamp(from - delta / 120d * step, 0, Viewer.ScrollableHeight);
        if (Math.Abs(to - from) < 0.01) return false;
        MoveTo(to);
        return true;
    }

    internal void Stop()
    {
        if (!_running) return;
        _running = false;
        _window = null;
        _startTime = _previousFrame = null;
        CompositionTarget.Rendering -= OnFrame;
    }

    internal void MoveTo(double offset)
    {
        var target = Math.Clamp(offset, 0, Viewer.ScrollableHeight);
        var start = Viewer.VerticalOffset;
        if (Math.Abs(target - start) < 0.01 || !PageMotion.GetEnabled(Viewer) || !SystemParameters.ClientAreaAnimation)
        {
            Stop();
            Viewer.ScrollToVerticalOffset(target);
            return;
        }

        _from = _lastOffset = start;
        _target = target;
        _startTime = null;
        if (_running) return;
        _running = true;
        _window = Window.GetWindow(Viewer);
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!Viewer.IsVisible || _window is { WindowState: WindowState.Minimized })
        {
            Stop();
            return;
        }
        if (e is not RenderingEventArgs frame || _previousFrame == frame.RenderingTime) return;
        _previousFrame = frame.RenderingTime;
        _startTime ??= frame.RenderingTime;
        var progress = Math.Clamp((frame.RenderingTime - _startTime.Value).TotalMilliseconds / 205, 0, 1);
        var offset = Math.Clamp(_from + (_target - _from) * progress, 0, Viewer.ScrollableHeight);
        if (progress >= 1 || Math.Abs(offset - _lastOffset) >= 0.25)
        {
            _lastOffset = offset;
            Viewer.ScrollToVerticalOffset(offset);
        }
        if (progress >= 1) Stop();
    }
}
