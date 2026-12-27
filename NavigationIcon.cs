// BY @YUZUCREATION
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml.Linq;

namespace Otobiyori;

public sealed class NavigationIconExtension(string name) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Load(name);

    internal static Geometry Load(string name)
    {
        var uri = new Uri($"Assets/Navigation/{name}.svg", UriKind.Relative);
        using var stream = Application.GetResourceStream(uri)?.Stream
                           ?? throw new InvalidOperationException($"Navigation icon is unavailable: {name}");
        var svg = XElement.Load(stream);
        var geometry = new GeometryGroup();
        // Packaged SVGs use paths in a 24 by 24 view box. The view supplies their stroke or fill.
        foreach (var path in svg.Elements(svg.Name.Namespace + "path"))
        {
            geometry.Children.Add(Geometry.Parse((string?)path.Attribute("d") ?? string.Empty));
        }

        geometry.Freeze();
        return geometry;
    }
}
