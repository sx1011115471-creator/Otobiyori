// BY @YUZUCREATION
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Otobiyori;

public partial class BrandEntrance : Window
{
    private const double ClearRadius = 0.58;
    private static readonly TimeSpan RevealDelay = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan RevealDuration = TimeSpan.FromMilliseconds(840);
    private readonly double _cornerRadius;
    private readonly DispatcherTimer _timeout = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(1450) };
    private Storyboard? _running;
    private bool _finished;

    internal BrandEntrance(ImageSource snapshot, double cornerRadius)
    {
        InitializeComponent();
        Reveal.Source = snapshot;
        _cornerRadius = cornerRadius;
        _timeout.Tick += (_, _) => Finish();
    }

    internal event EventHandler? Finished;

    internal void Start()
    {
        _timeout.Start();
        Show();
    }

    private void OnFirstFrameRendered(object? sender, EventArgs e)
    {
        if (_running is not null || _finished) return;

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        Reveal.Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), _cornerRadius, _cornerRadius);
        Reveal.OpacityMask = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = center,
            GradientOrigin = center,
            RadiusX = 0.1,
            RadiusY = 0.1,
            GradientStops =
            [
                new GradientStop(Colors.White, 0),
                new GradientStop(Colors.White, ClearRadius),
                new GradientStop(Color.FromArgb(130, 255, 255, 255), 0.80),
                new GradientStop(Colors.Transparent, 1),
            ],
        };
        Reveal.Opacity = 1;

        var storyboard = new Storyboard();
        var reach = Math.Sqrt(center.X * center.X + center.Y * center.Y) / ClearRadius + 2;
        ExpandMask(storyboard, RadialGradientBrush.RadiusXProperty, reach);
        ExpandMask(storyboard, RadialGradientBrush.RadiusYProperty, reach);
        Add(storyboard, Badge, new PropertyPath(OpacityProperty),
            new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(510))
            {
                BeginTime = TimeSpan.FromMilliseconds(315),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });

        _running = storyboard;
        storyboard.Completed += OnCompleted;
        storyboard.Begin(this, HandoffBehavior.SnapshotAndReplace, isControllable: true);
    }

    private void OnCompleted(object? sender, EventArgs e) => Finish();

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        _timeout.Stop();
        Finished?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timeout.Stop();
        if (_running is { } storyboard)
        {
            storyboard.Completed -= OnCompleted;
            storyboard.Remove(this);
            _running = null;
        }

        base.OnClosed(e);
    }

    private void ExpandMask(Storyboard storyboard, DependencyProperty radius, double reach) =>
        Add(storyboard, Reveal, new PropertyPath("(0).(1)", OpacityMaskProperty, radius),
            new DoubleAnimation(0.1, reach, RevealDuration)
            {
                BeginTime = RevealDelay,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });

    private static void Add(Storyboard storyboard, FrameworkElement element, PropertyPath property, Timeline timeline)
    {
        Storyboard.SetTarget(timeline, element);
        Storyboard.SetTargetProperty(timeline, property);
        storyboard.Children.Add(timeline);
    }
}
