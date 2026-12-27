// BY @YUZUCREATION
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace Otobiyori;

public sealed class BrandIconExtension : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => BrandArtwork.Icon;
}

internal static class BrandArtwork
{
    public static DrawingImage Icon { get; } = Load();

    private static DrawingImage Load()
    {
        using var stream = Application.GetResourceStream(new Uri("Assets/Brand/PlayerMark.json", UriKind.Relative))?.Stream
                           ?? throw new InvalidOperationException("The application mark is unavailable.");
        using var document = JsonDocument.Parse(stream);
        var mark = document.RootElement;
        var size = mark.GetProperty("size").GetDouble();
        var center = ReadPoint(mark.GetProperty("center"));
        var silhouette = DrawSilhouette(mark.GetProperty("petals").EnumerateArray().ToArray());
        var radius = mark.GetProperty("heartRadius").GetDouble();
        var face = new CombinedGeometry(GeometryCombineMode.Exclude, silhouette, new EllipseGeometry(center, radius, radius));
        face.Freeze();

        var pigment = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        foreach (var stop in mark.GetProperty("pigment").EnumerateArray())
        {
            var color = (Color)ColorConverter.ConvertFromString(stop.GetProperty("color").GetString()!)!;
            pigment.GradientStops.Add(new GradientStop(color, stop.GetProperty("offset").GetDouble()));
        }

        pigment.Freeze();

        var drawing = new DrawingGroup
        {
            Children =
            [
                new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, size, size))),
                new GeometryDrawing(pigment, null, face),
            ],
        };
        var icon = new DrawingImage(drawing);
        icon.Freeze();
        return icon;
    }

    private static StreamGeometry DrawSilhouette(JsonElement[] petals)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(ReadPoint(petals[0].GetProperty("start")), isFilled: true, isClosed: true);
            foreach (var petal in petals)
            {
                foreach (var curve in petal.GetProperty("curves").EnumerateArray())
                {
                    path.BezierTo(ReadPoint(curve), ReadPoint(curve, 2), ReadPoint(curve, 4), true, true);
                }
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static Point ReadPoint(JsonElement element, int index = 0) =>
        new(element[index].GetDouble(), element[index + 1].GetDouble());
}
