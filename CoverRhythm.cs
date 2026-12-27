// BY @YUZUCREATION
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using NAudio.Wave;

namespace Otobiyori;

internal sealed class CoverPulse(float[] levels, float[] peaks)
{
    internal const double Interval = 0.04;
    internal int Length => levels.Length;
    internal double LevelAt(int index, double fraction) =>
        levels[index] + (levels[Math.Min(index + 1, levels.Length - 1)] - levels[index]) * fraction;
    internal float PeakAt(int index) => peaks[index];

    internal static CoverPulse Analyze(string path, CancellationToken token)
    {
        using var reader = AudioFileStreams.Open(path);
        var input = reader as ISampleProvider ?? reader.ToSampleProvider();
        var frames = Math.Max(1, (int)Math.Round(input.WaveFormat.SampleRate * Interval));
        var samples = new float[frames * input.WaveFormat.Channels];
        var energy = new List<float>();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var size = 0;
            while (size < samples.Length)
            {
                var read = input.Read(samples, size, samples.Length - size);
                if (read == 0) break;
                size += read;
            }
            if (size == 0) break;
            var total = 0d;
            for (var i = 0; i < size; i++) total += samples[i] * samples[i];
            energy.Add((float)Math.Sqrt(total / size));
        }

        token.ThrowIfCancellationRequested();
        var levels = energy.ToArray();
        if (levels.Length == 0) return new CoverPulse([], []);
        energy.Sort();
        var loudness = Math.Max(0.015f, energy[(int)((energy.Count - 1) * 0.93)]);
        var peaks = new float[levels.Length];
        var average = 0d;
        var lastPeak = -8;
        for (var index = 0; index < levels.Length; index++)
        {
            var level = Math.Clamp(levels[index] / loudness, 0, 1.2f);
            levels[index] = level;
            var next = index + 1 < levels.Length ? levels[index + 1] / loudness : 0;
            if (index - lastPeak >= 6 && level > 0.20 && level >= next * 0.94 && level > average * 1.14 + 0.03)
            {
                peaks[index] = Math.Clamp(level, 0.25f, 1);
                lastPeak = index;
            }
            average = average * 0.83 + level * 0.17;
        }
        return new CoverPulse(levels, peaks);
    }
}

public sealed class CoverRhythm : FrameworkElement
{
    private const double SyncWindow = 0.35;
    private const double CoverRadius = 163;
    private static readonly WaveSample[] WaveSamples = Enumerable.Range(0, 96).Select(index =>
    {
        var angle = Math.Tau * index / 96;
        return new WaveSample(new Vector(Math.Cos(angle), Math.Sin(angle)),
            new Vector(Math.Sin(angle * 7), Math.Cos(angle * 7)),
            new Vector(Math.Sin(angle * 11), Math.Cos(angle * 11)));
    }).ToArray();
    internal static readonly Geometry Blossom = FrozenGeometry(
        "M0,-2 C-1,-9 -8,-9 -8,-4 C-8,-1 -5,0 -2,1 C-8,0 -11,6 -6,8 C-3,9 -1,6 0,3 C0,9 6,12 8,7 C9,4 5,2 2,1 C8,3 12,-2 8,-5 C6,-7 3,-5 1,-2 C3,-7 0,-10 -2,-7 C-3,-5 -1,-3 0,-2 Z");
    internal static readonly Geometry Petal = FrozenGeometry("M0,5 Q-7,1 -3,-5 L0,-3 L3,-5 Q7,1 0,5 Z");
    private static readonly Brush WarmWave = FrozenBrush(255, 171, 196);
    private static readonly Brush CoolWave = FrozenBrush(222, 141, 188);
    private static readonly Brush BlossomPaint = FrozenBrush(255, 194, 214);
    private static readonly Brush PetalPaint = FrozenBrush(224, 136, 172);
    private static readonly Brush BlossomCore = FrozenBrush(255, 220, 198);
    private readonly DrawingVisual _waves = new();
    private CoverPulse? _pulse;
    private double _seconds;
    private double _correction;
    private long _sampleTime = Stopwatch.GetTimestamp();
    private long _lastFrame;
    private bool _playing;
    private bool _rendering;

    internal bool Round { get; set; } = true;
    internal bool WindowMoving { get; set; }
    internal bool WindowForeground { get; set; }

    public CoverRhythm()
    {
        AddVisualChild(_waves);
        IsVisibleChanged += (_, _) => UpdateRendering();
        Unloaded += (_, _) => StopRendering();
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => index == 0 ? _waves : throw new ArgumentOutOfRangeException(nameof(index));

    internal void UsePulse(CoverPulse? pulse)
    {
        _pulse = pulse;
        UpdateRendering();
    }

    internal void SetPosition(double seconds, bool immediate)
    {
        var stamp = Stopwatch.GetTimestamp();
        if (immediate || !_playing)
        {
            _seconds = seconds;
            _correction = 0;
        }
        else
        {
            _seconds = TimeAt(stamp);
            _correction = Math.Clamp(seconds - _seconds, -0.14, 0.14);
        }
        _sampleTime = stamp;
    }

    internal void SetPlaying(bool playing)
    {
        if (_playing == playing) return;
        var stamp = Stopwatch.GetTimestamp();
        _seconds = TimeAt(stamp);
        _correction = 0;
        _playing = playing;
        _sampleTime = stamp;
        UpdateRendering();
    }

    private double TimeAt(long stamp)
    {
        if (!_playing) return _seconds;
        var elapsed = Stopwatch.GetElapsedTime(_sampleTime, stamp).TotalSeconds;
        return _seconds + elapsed + _correction * Math.Min(1, elapsed / SyncWindow);
    }

    private void UpdateRendering()
    {
        if (IsVisible && _playing && _pulse is { Length: > 0 } && SystemParameters.ClientAreaAnimation)
        {
            if (!_rendering)
            {
                CompositionTarget.Rendering += OnFrame;
                _rendering = true;
            }
        }
        else StopRendering();
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        CompositionTarget.Rendering -= OnFrame;
        _rendering = false;
        _waves.RenderOpen().Close();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_pulse is not { Length: > 0 } pulse || ActualWidth <= 0 || ActualHeight <= 0) return;

        var stamp = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_lastFrame, stamp).TotalMilliseconds < (WindowMoving || !WindowForeground ? 32 : 16)) return;
        _lastFrame = stamp;

        using var context = _waves.RenderOpen();
        var now = TimeAt(stamp);
        var sample = Math.Clamp(now / CoverPulse.Interval, 0, pulse.Length - 1);
        var position = (int)sample;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var intensity = pulse.LevelAt(position, sample - position);
        if (intensity > 0.025)
            DrawWave(context, center, 4 + 6 * intensity, 2 + 5 * intensity, now * 2.5, 0.34 * intensity, 1.35, warm: true);

        for (var frame = Math.Max(0, position - 28); frame <= position; frame++)
        {
            var strength = pulse.PeakAt(frame);
            if (strength <= 0) continue;
            var age = now - frame * CoverPulse.Interval;
            if (age is < 0 or > 1.1) continue;
            var progress = age / 1.1;
            var spread = 4 + (1 - Math.Pow(1 - progress, 2)) * 43;
            var opacity = (1 - progress) * (1 - progress) * strength;
            var height = (4 + 9 * strength) * (1 - progress * 0.60);
            var phase = frame * 0.38 - progress * Math.Tau;
            DrawWave(context, center, spread, height, phase, opacity * 0.67, 1.7 - progress * 0.70, warm: false);
            if (age > 0.12)
                DrawWave(context, center, Math.Max(2, spread - 12), height * 0.65, phase + 1.8,
                    opacity * 0.35 * Math.Min(1, (age - 0.12) / 0.12), 1, warm: true);
            DrawPetals(context, center, frame, progress, opacity);
        }
    }

    private void DrawWave(DrawingContext context, Point center, double spread, double height, double phase, double opacity, double line, bool warm)
    {
        if (opacity < 0.01) return;
        var pen = new Pen(warm ? WarmWave : CoolWave, line);
        context.PushOpacity(opacity);
        context.DrawGeometry(null, pen, CreateWaveOutline(center, spread, height, phase));
        context.Pop();
    }

    private StreamGeometry CreateWaveOutline(Point center, double spread, double height, double phase)
    {
        var primary = new Vector(Math.Cos(phase), Math.Sin(phase));
        var detail = new Vector(Math.Cos(phase * 0.61), -Math.Sin(phase * 0.61));
        var half = CoverRadius + spread;
        var corner = 18 + spread * 0.57;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            for (var index = 0; index < WaveSamples.Length; index++)
            {
                var sample = WaveSamples[index];
                var crest = Vector.Multiply(sample.Primary, primary) * 0.78 + Vector.Multiply(sample.Detail, detail) * 0.22;
                var baseRadius = Round ? half : RoundedSquareRadius(sample.Ray, half, corner);
                var radius = baseRadius + Math.Max(1 - spread, crest * height);
                var point = center + sample.Ray * radius;
                if (index == 0) path.BeginFigure(point, isFilled: false, isClosed: true);
                else path.LineTo(point, isStroked: true, isSmoothJoin: true);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static double RoundedSquareRadius(Vector ray, double half, double corner)
    {
        var x = Math.Abs(ray.X);
        var y = Math.Abs(ray.Y);
        var side = half / Math.Max(x, y);
        var inner = half - corner;
        if (side * Math.Min(x, y) <= inner) return side;
        var delta = (x - y) * inner;
        return (x + y) * inner + Math.Sqrt(Math.Max(0, corner * corner - delta * delta));
    }

    private readonly record struct WaveSample(Vector Ray, Vector Primary, Vector Detail);

    private void DrawPetals(DrawingContext context, Point center, int seed, double progress, double opacity)
    {
        for (var index = 0; index < 4; index++)
        {
            var side = (seed + index) % 4;
            var travel = ((seed * 23 + index * 119) % 275) - 137;
            var radial = 166 + 49 * progress;
            var drift = travel + (index % 2 == 0 ? -25 : 25) * progress;
            var offset = Round ? AroundRecord(side, drift, radial) : side switch
            {
                0 => new Vector(drift, -radial),
                1 => new Vector(radial, drift),
                2 => new Vector(drift, radial),
                _ => new Vector(-radial, drift),
            };
            var point = center + offset;
            var blossom = index == 0;
            var scale = (blossom ? 0.84 : 0.72) * (0.62 + progress * 0.5);
            var transform = Matrix.Identity;
            transform.Scale(scale, scale);
            transform.Rotate((seed % 13) * 21 + progress * 130);
            transform.Translate(point.X, point.Y);
            context.PushTransform(new MatrixTransform(transform));
            context.PushOpacity(opacity * (blossom ? 0.9 : 0.70));
            context.DrawGeometry(blossom ? BlossomPaint : PetalPaint, null, blossom ? Blossom : Petal);
            context.Pop();
            if (blossom)
            {
                context.PushOpacity(opacity * 0.71);
                context.DrawEllipse(BlossomCore, null, new Point(0, 0), 1.8, 1.8);
                context.Pop();
            }
            context.Pop();
        }
    }

    private static Vector AroundRecord(int side, double drift, double radial)
    {
        var angle = (side - 1 + drift / 275) * Math.PI / 2;
        return new Vector(Math.Cos(angle) * radial, Math.Sin(angle) * radial);
    }

    private static Brush FrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Geometry FrozenGeometry(string path)
    {
        var geometry = Geometry.Parse(path);
        geometry.Freeze();
        return geometry;
    }
}
