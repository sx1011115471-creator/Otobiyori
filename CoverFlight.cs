// BY @YUZUCREATION
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;

namespace Otobiyori;

internal static class CoverFlight
{
    internal const int Duration = 710;
    private const double CameraDepth = 1260;
    private const double FieldOfView = 42;
    private const double HalfThickness = 0.012;
    private static readonly Material Edge = MakeMaterial(new SolidColorBrush(Color.FromRgb(160, 106, 138)));
    private static readonly Material Back = MakeMaterial(new LinearGradientBrush(
        Color.FromRgb(107, 66, 106), Color.FromRgb(45, 28, 48), new Point(0, 0), new Point(1, 1)));

    internal static void Start(Viewport3D viewport, ImageBrush cover, bool round, Point start, Point finish,
        double startWidth, double finishWidth, double platterAngle)
    {
        viewport.Children.Clear();
        viewport.Camera = new PerspectiveCamera(new Point3D(0, 0, CameraDepth), new Vector3D(0, 0, -1),
            new Vector3D(0, 1, 0), FieldOfView);

        var pixel = 2 * CameraDepth * Math.Tan(FieldOfView * Math.PI / 360) / viewport.ActualWidth;
        Point3D ToWorld(Point point) => new((point.X - viewport.ActualWidth / 2) * pixel,
            (viewport.ActualHeight / 2 - point.Y) * pixel, 0);
        var from = ToWorld(start);
        var landing = ToWorld(finish);
        var fullSize = finishWidth * pixel;
        var initialSize = Math.Min(startWidth * pixel, fullSize * 0.25);
        var size = new ScaleTransform3D(fullSize, fullSize, fullSize);
        var pitch = new AxisAngleRotation3D(new Vector3D(1, 0, 0), 0);
        var yaw = new AxisAngleRotation3D(new Vector3D(0, 1, 0), 0);
        var bank = new AxisAngleRotation3D(new Vector3D(0, 0, 1), -platterAngle);
        var seatDepth = -fullSize * HalfThickness;
        var course = new TranslateTransform3D(landing.X, landing.Y, seatDepth);
        var perimeter = Perimeter(round);
        var group = new Model3DGroup
        {
            Transform = new Transform3DGroup
            {
                Children = { size, new RotateTransform3D(pitch), new RotateTransform3D(yaw), new RotateTransform3D(bank), course },
            },
            Children =
            {
                new GeometryModel3D(Face(perimeter, front: true), new DiffuseMaterial(cover)),
                new GeometryModel3D(Face(perimeter, front: false), Back),
                new GeometryModel3D(Rim(perimeter), Edge),
            },
        };
        viewport.Children.Add(new ModelVisual3D
        {
            Content = group,
            Children = { new ModelVisual3D { Content = new AmbientLight(Colors.White) } },
        });

        Motion(course, TranslateTransform3D.OffsetXProperty, (0, from.X), (300, (from.X + landing.X) / 2 + 16 * pixel),
            (565, landing.X + 7 * pixel), (Duration, landing.X));
        Motion(course, TranslateTransform3D.OffsetYProperty, (0, from.Y), (280, (from.Y + landing.Y) / 2 + 57 * pixel),
            (565, landing.Y + 15 * pixel), (Duration, landing.Y));
        Motion(course, TranslateTransform3D.OffsetZProperty, (0, 0), (350, 147), (Duration, seatDepth));
        Motion(pitch, AxisAngleRotation3D.AngleProperty, (0, -24), (340, 12), (565, -3), (Duration, 0));
        var flip = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        flip.KeyFrames.Add(new DiscreteDoubleKeyFrame(-164, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        flip.KeyFrames.Add(new SplineDoubleKeyFrame(9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(555)),
            new KeySpline(0.44, 0.08, 0.41, 1)));
        flip.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(Duration)),
            new KeySpline(0.36, 0, 0.40, 1)));
        yaw.BeginAnimation(AxisAngleRotation3D.AngleProperty, flip);
        Motion(bank, AxisAngleRotation3D.AngleProperty, (0, 13 - platterAngle), (370, -9 - platterAngle), (Duration, -platterAngle));
        foreach (var property in new[] { ScaleTransform3D.ScaleXProperty, ScaleTransform3D.ScaleYProperty, ScaleTransform3D.ScaleZProperty })
            Motion(size, property, (0, initialSize), (380, fullSize * 0.84), (565, fullSize * 1.017), (Duration, fullSize));
    }

    internal static void Motion(IAnimatable target, DependencyProperty property, params (int Milliseconds, double Value)[] points)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        foreach (var (time, value) in points)
            animation.KeyFrames.Add(new SplineDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(time)),
                new KeySpline(0.26, 0.56, 0.38, 1)));
        target.BeginAnimation(property, animation);
    }

    private static Point[] Perimeter(bool round)
    {
        if (round)
        {
            return Enumerable.Range(0, 72).Select(index =>
            {
                var angle = index * Math.Tau / 72;
                return new Point(Math.Cos(angle) * 0.5, Math.Sin(angle) * 0.5);
            }).ToArray();
        }

        const double radius = 0.053;
        var edge = 0.5 - radius;
        var centers = new Point[] { new(edge, edge), new(-edge, edge), new(-edge, -edge), new(edge, -edge) };
        return centers.SelectMany((center, corner) => Enumerable.Range(0, 9).Select(index =>
        {
            var angle = (corner * 8 + index) * Math.PI / 16;
            return center + new Vector(Math.Cos(angle) * radius, Math.Sin(angle) * radius);
        })).ToArray();
    }

    private static MeshGeometry3D Face(Point[] outline, bool front)
    {
        var depth = front ? HalfThickness : -HalfThickness;
        var mesh = new MeshGeometry3D();
        mesh.Positions.Add(new Point3D(0, 0, depth));
        mesh.TextureCoordinates.Add(new Point(0.5, 0.5));
        foreach (var point in outline)
        {
            mesh.Positions.Add(new Point3D(point.X, point.Y, depth));
            mesh.TextureCoordinates.Add(new Point(point.X + 0.5, 0.5 - point.Y));
        }
        for (var i = 0; i < outline.Length; i++)
        {
            var next = (i + 1) % outline.Length;
            mesh.TriangleIndices.Add(0);
            mesh.TriangleIndices.Add(1 + (front ? i : next));
            mesh.TriangleIndices.Add(1 + (front ? next : i));
        }
        mesh.Freeze();
        return mesh;
    }

    private static MeshGeometry3D Rim(Point[] outline)
    {
        var mesh = new MeshGeometry3D();
        for (var i = 0; i < outline.Length; i++)
        {
            var a = outline[i];
            var b = outline[(i + 1) % outline.Length];
            var start = mesh.Positions.Count;
            mesh.Positions.Add(new Point3D(a.X, a.Y, HalfThickness));
            mesh.Positions.Add(new Point3D(a.X, a.Y, -HalfThickness));
            mesh.Positions.Add(new Point3D(b.X, b.Y, HalfThickness));
            mesh.Positions.Add(new Point3D(b.X, b.Y, -HalfThickness));
            foreach (var index in new[] { 0, 1, 2, 2, 1, 3 }) mesh.TriangleIndices.Add(start + index);
        }
        mesh.Freeze();
        return mesh;
    }

    private static Material MakeMaterial(Brush brush)
    {
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }
}
