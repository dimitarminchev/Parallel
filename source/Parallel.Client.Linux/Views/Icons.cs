using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;

namespace Parallel.Client.Linux.Views;

/// <summary>
/// The client's icons (Resources/Images/*.svg of the MAUI app, embedded) as vector images. They are single
/// path, circle or rect shapes on a 24x24 view box, so they are converted to Avalonia geometry directly.
/// </summary>
public static class Icons
{
    private static readonly Dictionary<string, IImage> Cache = new();

    /// <summary>An icon by file name without extension, e.g. "ic_mic".</summary>
    public static IImage Get(string name)
    {
        if (Cache.TryGetValue(name, out var image)) return image;
        using var stream = typeof(Icons).Assembly.GetManifestResourceStream(name + ".svg")
            ?? throw new ArgumentException($"Unknown icon {name}");
        image = Parse(XDocument.Load(stream).Root!);
        Cache[name] = image;
        return image;
    }

    private static IImage Parse(XElement svg)
    {
        var box = (svg.Attribute("viewBox")?.Value ?? "0 0 24 24").Split(' ', ',', StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
        var group = new DrawingGroup();
        // A transparent rectangle the size of the view box keeps the icon's padding when it is scaled.
        group.Children.Add(new GeometryDrawing { Brush = Brushes.Transparent, Geometry = new RectangleGeometry(new Rect(box[0], box[1], box[2], box[3])) });

        foreach (var shape in svg.Descendants())
        {
            Geometry? geometry = shape.Name.LocalName switch
            {
                "path" => Geometry.Parse(shape.Attribute("d")!.Value),
                "circle" => new EllipseGeometry(new Rect(
                    Attr(shape, "cx") - Attr(shape, "r"), Attr(shape, "cy") - Attr(shape, "r"), 2 * Attr(shape, "r"), 2 * Attr(shape, "r"))),
                "rect" => new RectangleGeometry(new Rect(Attr(shape, "x"), Attr(shape, "y"), Attr(shape, "width"), Attr(shape, "height")))
                {
                    RadiusX = Attr(shape, "rx"),
                    RadiusY = Attr(shape, "rx"),
                },
                _ => null,
            };
            if (geometry == null) continue;
            var fill = shape.Attribute("fill")?.Value;
            group.Children.Add(new GeometryDrawing
            {
                Geometry = geometry,
                Brush = fill is null or "" ? Brushes.White : new SolidColorBrush(Color.Parse(fill)),
            });
        }
        return new DrawingImage(group);
    }

    private static double Attr(XElement element, string name) =>
        element.Attribute(name) is { } a ? Number(a.Value) : 0;

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
}
