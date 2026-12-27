// BY @YUZUCREATION
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Otobiyori;

public sealed class PlaybackSeekSlider : Slider
{
    public static readonly DependencyProperty DisplayPositionProperty = DependencyProperty.Register(
        nameof(DisplayPosition), typeof(double), typeof(PlaybackSeekSlider), new PropertyMetadata(0d));

    public double DisplayPosition => (double)GetValue(DisplayPositionProperty);

    internal void ShowPosition(double position, bool animate)
    {
        var destination = Math.Clamp(position, Minimum, Maximum);
        if (animate && Math.Abs(destination - (double)GetAnimationBaseValue(DisplayPositionProperty)) < 0.0001) return;
        var start = DisplayPosition;
        BeginAnimation(DisplayPositionProperty, null);
        SetValue(DisplayPositionProperty, destination);
        if (animate && Math.Abs(start - destination) is > 0.002 and < 0.75)
            BeginAnimation(DisplayPositionProperty, new DoubleAnimation(start, destination, TimeSpan.FromMilliseconds(195))
            {
                FillBehavior = FillBehavior.Stop,
            });
    }
}

public sealed class RollingElapsed : StackPanel
{
    private readonly List<Digit> _digits = [];
    public string Text { get; private set; } = "";

    public RollingElapsed()
    {
        Orientation = Orientation.Horizontal;
        Show("00:00", animate: false);
    }

    internal void Show(string value, bool animate)
    {
        if (Text == value) return;
        if (value.Length != _digits.Count)
        {
            Children.Clear();
            _digits.Clear();
            foreach (var glyph in value)
            {
                var cell = new Digit(glyph == ':');
                _digits.Add(cell);
                Children.Add(cell.Surface);
            }
            animate = false;
        }

        Text = value;
        AutomationProperties.SetName(this, value);
        for (var index = 0; index < value.Length; index++)
            _digits[index].Show(value[index].ToString(), animate);
    }

    private sealed class Digit
    {
        private const double LineHeight = 17;
        private readonly TextBlock _current = Glyph();
        private readonly TextBlock _previous = Glyph();
        private readonly TranslateTransform _incoming = new();
        private readonly TranslateTransform _outgoing = new();

        internal Grid Surface { get; }

        internal Digit(bool colon)
        {
            Surface = new Grid { Height = LineHeight, Width = colon ? 4 : 8, ClipToBounds = true };
            _current.RenderTransform = _incoming;
            _previous.RenderTransform = _outgoing;
            _previous.Opacity = 0;
            Surface.Children.Add(_previous);
            Surface.Children.Add(_current);
        }

        internal void Show(string text, bool animate)
        {
            if (_current.Text == text) return;
            var last = _current.Text;
            _current.Text = text;
            _incoming.BeginAnimation(TranslateTransform.YProperty, null);
            _outgoing.BeginAnimation(TranslateTransform.YProperty, null);
            _previous.BeginAnimation(OpacityProperty, null);
            if (!animate || last.Length == 0) return;

            _previous.Text = last;
            var duration = TimeSpan.FromMilliseconds(150);
            _incoming.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(LineHeight, 0, duration) { FillBehavior = FillBehavior.Stop });
            _outgoing.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, -LineHeight, duration) { FillBehavior = FillBehavior.Stop });
            _previous.BeginAnimation(OpacityProperty,
                new DoubleAnimation(1, 0, duration) { FillBehavior = FillBehavior.Stop });
        }

        private static TextBlock Glyph() => new()
        {
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = false,
        };
    }
}
