using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using PressPlay.Models;

namespace PressPlay.Serialization;

/// <summary>Reads the titles saved by the title editor of the previous version, which were lists of WPF objects.</summary>
internal static class LegacyTitle
{
    /// <summary>The only size that editor worked with.</summary>
    private const double Width = 1448, Height = 995;

    public static TitleDesign Parse(string json)
    {
        var root = JsonNode.Parse(json);
        var list = root as JsonArray ?? (root as JsonObject)?["$values"] as JsonArray ?? throw new JsonException("It isn't a title.");
        var design = new TitleDesign { Width = Width, Height = Height };
        foreach (var element in list.OfType<JsonObject>())
            if (Read(element) is { } layer) design.Layers.Add(layer);
        return design;
    }

    private static TitleLayer? Read(JsonObject e)
    {
        string type = Text(e, "$type").Split(',')[0].Split('.')[^1];
        var layer = new TitleLayer { Name = Text(e, "Name"), Rotation = Number(e, "Rotation", 0), Opacity = Math.Clamp(Number(e, "Opacity", 1), 0, 1) };
        void Place(double[] r)
        {
            if (r.Length >= 4) (layer.X, layer.Y, layer.Width, layer.Height) = (r[0], r[1], r[2], r[3]);
        }
        void Shape()
        {
            layer.Fill = Colour(e, "FillColor") ?? Colors.Transparent;
            layer.Outline = Colour(e, "StrokeColor");
            layer.OutlineWidth = Number(e, "StrokeThickness", 1);
        }
        switch (type)
        {
            case "TextElement":
                layer.Kind = TitleLayerKind.Text;
                (layer.Text, layer.Font, layer.Size, layer.Fill) = (Text(e, "Text"), Text(e, "FontFamily"), Number(e, "FontSize", 48), Colour(e, "FontColor") ?? Colors.White);
                if (layer.Font.Length == 0) layer.Font = "Segoe UI";
                layer.LineHeight = 1.33;
                var side = Text(e, "Alignment");
                layer.Side = side is "2" or "Center" ? TextSide.Center : side is "1" or "Right" ? TextSide.Right : TextSide.Left;
                layer.Width = Rendering.TitlePainter.WidthOf(layer);
                var at = Numbers(e, "Position");
                if (at.Length >= 2) (layer.X, layer.Y) = (at[0] - (layer.Side == TextSide.Center ? layer.Width / 2 : layer.Side == TextSide.Right ? layer.Width : 0), at[1]);
                if (e["DropShadow"]?.GetValueKind() == JsonValueKind.True)
                {
                    layer.Shadow = Colour(e, "ShadowColor") ?? Colors.Black;
                    var offset = Numbers(e, "ShadowOffset");
                    if (offset.Length >= 2) (layer.ShadowX, layer.ShadowY) = (offset[0], offset[1]);
                    layer.ShadowBlur = 4;
                }
                return layer;

            case "RectangleElement":
                layer.Kind = TitleLayerKind.Rectangle;
                Place(Numbers(e, "Rect"));
                Shape();
                return layer;

            case "GradientRectangleElement":
                layer.Kind = TitleLayerKind.Rectangle;
                Place(Numbers(e, "Rect"));
                var stops = ((e["GradientStops"] as JsonArray) ?? (e["GradientStops"] as JsonObject)?["$values"] as JsonArray)?.OfType<JsonObject>().OrderBy(s => Number(s, "Offset", 0)).ToList();
                layer.Fill = stops is { Count: > 0 } ? Colour(stops[0], "Color") ?? Colors.Red : Colors.Red;
                layer.FillEnd = stops is { Count: > 1 } ? Colour(stops[^1], "Color") : Colors.Yellow;
                var (from, to) = (Numbers(e, "StartPoint"), Numbers(e, "EndPoint"));
                layer.FillAngle = from.Length >= 2 && to.Length >= 2 ? Math.Atan2((to[1] - from[1]) * layer.Height, (to[0] - from[0]) * layer.Width) * 180 / Math.PI : 45;
                return layer;

            case "EllipseElement":
                layer.Kind = TitleLayerKind.Ellipse;
                var center = Numbers(e, "Center");
                var (rx, ry) = (Number(e, "RadiusX", 50), Number(e, "RadiusY", 50));
                if (center.Length >= 2) Place(new[] { center[0] - rx, center[1] - ry, rx * 2, ry * 2 });
                Shape();
                return layer;

            case "LineElement":
                // It could only draw them flat, from one side to the other.
                layer.Kind = TitleLayerKind.Rectangle;
                var (start, end) = (Numbers(e, "Start"), Numbers(e, "End"));
                double thickness = Number(e, "StrokeThickness", 5);
                if (start.Length >= 2 && end.Length >= 2) Place(new[] { Math.Min(start[0], end[0]), start[1] - thickness / 2, Math.Max(1, Math.Abs(end[0] - start[0])), thickness });
                layer.Fill = Colour(e, "StrokeColor") ?? Colors.White;
                return layer;

            case "ImageElement" or "SvgElement":
                layer.Kind = TitleLayerKind.Image;
                Place(Numbers(e, "Rect"));
                layer.ImagePath = Text(e, type == "ImageElement" ? "ImagePath" : "SvgPath");
                return layer;

            default:
                return null;
        }
    }

    private static string Text(JsonObject e, string key) => e[key] is JsonValue value ? value.ToString() : "";

    private static double Number(JsonObject e, string key, double usual) =>
        double.TryParse(Text(e, key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : usual;

    /// <summary>Points and rectangles were written as "x,y" and "x,y,width,height".</summary>
    private static double[] Numbers(JsonObject e, string key) =>
        Text(e, key).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0).ToArray();

    private static Color? Colour(JsonObject e, string key) => ProjectJson.TryParseColor(Text(e, key), out var color) ? color : null;
}
