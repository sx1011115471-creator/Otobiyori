// BY @YUZUCREATION
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Otobiyori;

public sealed class SakuraDrift : FrameworkElement
{
    private readonly ContainerVisual _scene = new();
    private readonly Particle[] _particles = new Particle[23];
    private ImageSource[]? _sprites;
    private TimeSpan? _lastFrame;
    private bool _rendering;
    private bool _presentationEnabled;

    public SakuraDrift()
    {
        AddVisualChild(_scene);
        Loaded += (_, _) => UpdateRendering();
        IsVisibleChanged += (_, _) => UpdateRendering();
        Unloaded += (_, _) => StopRendering();
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => index == 0 ? _scene : throw new ArgumentOutOfRangeException(nameof(index));

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == PageMotion.EnabledProperty && IsLoaded) UpdateRendering();
    }

    internal void SetPresentationEnabled(bool enabled)
    {
        if (_presentationEnabled == enabled) return;
        _presentationEnabled = enabled;
        UpdateRendering();
    }

    private void UpdateRendering()
    {
        if (!_presentationEnabled || !IsLoaded || !IsVisible || !PageMotion.GetEnabled(this))
        {
            StopRendering();
            return;
        }
        if (_rendering) return;

        _rendering = true;
        _sprites ??=
        [
            CreateSprite(CoverRhythm.Petal, 1.2),
            CreateSprite(CoverRhythm.Petal, 3.6),
            CreateSprite(CoverRhythm.Blossom, 2.7),
        ];
        for (var index = 0; index < _particles.Length; index++)
        {
            var petal = _particles[index] ??= new Particle();
            petal.Reset(Random.Shared.NextDouble(), _sprites);
            _scene.Children.Add(petal.Visual);
        }
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnFrame;
        _lastFrame = null;
        _scene.Children.Clear();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs frame || ActualWidth <= 0 || ActualHeight <= 0) return;
        if (_lastFrame is { } previous && frame.RenderingTime - previous < TimeSpan.FromMilliseconds(32)) return;
        var elapsed = _lastFrame is { } last ? Math.Clamp((frame.RenderingTime - last).TotalSeconds, 0, 0.08) : 0;
        _lastFrame = frame.RenderingTime;
        foreach (var petal in _particles)
        {
            petal.Height += elapsed * petal.Speed / ActualHeight;
            petal.Age += elapsed;
            if (petal.Height * ActualHeight > ActualHeight + petal.Size)
                petal.Reset(-35 / ActualHeight, _sprites!);

            var x = petal.Position * ActualWidth + Math.Sin(petal.Age * 0.68 + petal.Phase) * petal.Drift;
            var y = petal.Height * ActualHeight;
            var size = petal.Size;
            var edgeFade = Math.Clamp(Math.Min(y + size, ActualHeight + size - y) / (2 * size), 0, 1);
            petal.Visual.Opacity = petal.Opacity * edgeFade;
            petal.Rotation.Angle = petal.Phase * 60 + petal.Age * petal.Turn;
            petal.Offset.X = x;
            petal.Offset.Y = y;
        }
    }

    private static ImageSource CreateSprite(Geometry shape, double blur)
    {
        var visual = new DrawingVisual { Effect = new BlurEffect { Radius = blur, RenderingBias = RenderingBias.Quality } };
        var brush = new LinearGradientBrush(Color.FromRgb(255, 202, 219), Color.FromRgb(223, 124, 170), 62);
        using (var context = visual.RenderOpen())
        {
            var scale = 33 / Math.Max(shape.Bounds.Width, shape.Bounds.Height);
            context.PushTransform(new TranslateTransform(24, 24));
            context.PushTransform(new ScaleTransform(scale, scale));
            context.DrawGeometry(brush, null, shape);
            context.Pop();
            context.Pop();
        }
        var image = new RenderTargetBitmap(48, 48, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    private sealed class Particle
    {
        public readonly DrawingVisual Visual = new();
        public readonly RotateTransform Rotation = new();
        public readonly TranslateTransform Offset = new();
        public double Height;
        public double Age;
        public double Position;
        public double Speed;
        public double Size;
        public double Drift;
        public double Phase;
        public double Turn;
        public double Opacity;

        public Particle() => Visual.Transform = new TransformGroup { Children = { Rotation, Offset } };

        public void Reset(double height, ImageSource[] sprites)
        {
            Height = height;
            Age = 0;
            Position = Random.Shared.NextDouble();
            Speed = 13 + Random.Shared.NextDouble() * 26;
            Size = 13 + Random.Shared.NextDouble() * 28;
            Drift = 10 + Random.Shared.NextDouble() * 31;
            Phase = Random.Shared.NextDouble() * Math.Tau;
            Turn = Random.Shared.NextDouble() * 44 - 22;
            Opacity = 0.10 + Random.Shared.NextDouble() * 0.17;
            Visual.Opacity = 0;
            using var drawing = Visual.RenderOpen();
            drawing.DrawImage(sprites[Random.Shared.Next(sprites.Length)], new Rect(-Size / 2, -Size / 2, Size, Size));
        }
    }
}
