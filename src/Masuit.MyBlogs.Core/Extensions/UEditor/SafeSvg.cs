using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Masuit.MyBlogs.Core.Extensions.UEditor;

internal static class SafeSvg
{
    public const int MaxBytes = 2 * 1024 * 1024;
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string XlinkNamespace = "http://www.w3.org/1999/xlink";

    private static readonly HashSet<string> Elements =
    [
        with(StringComparer.Ordinal),
        "svg", "g", "defs", "path", "rect", "circle", "ellipse", "line",
        "polyline", "polygon", "text", "tspan", "title", "desc", "linearGradient",
        "radialGradient", "stop"
    ];

    private static readonly HashSet<string> Attributes =
    [
        with(StringComparer.Ordinal),
        "id", "viewBox", "width", "height", "x", "y", "x1", "x2", "y1", "y2",
        "cx", "cy", "r", "rx", "ry", "fx", "fy", "fr", "d", "points", "transform",
        "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity",
        "stroke-linecap", "stroke-linejoin", "stroke-miterlimit", "stroke-dasharray",
        "stroke-dashoffset", "opacity", "display", "visibility", "color",
        "offset", "stop-color", "stop-opacity", "gradientUnits",
        "gradientTransform", "spreadMethod", "preserveAspectRatio", "font-family", "font-size", "font-weight",
        "font-style", "text-anchor", "dominant-baseline", "dx", "dy", "version"
    ];

    private static readonly Regex SafeValue = new(@"^[a-zA-Z0-9\s#.,%()+\-]*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex LocalUrl = new(@"^url\(#[a-zA-Z_][a-zA-Z0-9_.-]*\)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    public static bool IsSafe(Stream stream)
    {
        if (!stream.CanSeek || stream.Length == 0 || stream.Length > MaxBytes)
        {
            return false;
        }

        try
        {
            stream.Position = 0;
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes,
                IgnoreComments = true
            });
            bool root = false;
            int elements = 0;
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            var references = new List<string>();
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.ProcessingInstruction || reader.Depth > 64)
                {
                    return false;
                }

                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (!root)
                {
                    root = reader.LocalName == "svg" && reader.NamespaceURI == SvgNamespace;
                    if (!root) return false;
                }

                if (++elements > 10000 || reader.NamespaceURI != SvgNamespace || !Elements.Contains(reader.LocalName))
                {
                    return false;
                }

                var elementName = reader.LocalName;
                while (reader.MoveToNextAttribute())
                {
                    if (reader.NamespaceURI == XNamespace.Xmlns.NamespaceName || reader.Name == "xmlns")
                    {
                        if (reader.Value != SvgNamespace && reader.Value != XlinkNamespace) return false;
                        continue;
                    }

                    if (reader.NamespaceURI != "" || !Attributes.Contains(reader.LocalName) || !SafeValue.IsMatch(reader.Value))
                    {
                        return false;
                    }

                    if (reader.LocalName == "id" && !ids.TryAdd(reader.Value, elementName))
                    {
                        return false;
                    }

                    if (reader.Value.Contains("url", StringComparison.OrdinalIgnoreCase) &&
                        (!(reader.LocalName is "fill" or "stroke") || !LocalUrl.IsMatch(reader.Value)))
                    {
                        return false;
                    }
                    if (reader.Value.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                    {
                        references.Add(reader.Value[5..^1]);
                    }
                }
                reader.MoveToElement();
            }
            return root && references.All(id => ids.TryGetValue(id, out var element) && element is "linearGradient" or "radialGradient");
        }
        catch (XmlException)
        {
            return false;
        }
        finally
        {
            stream.Position = 0;
        }
    }
}
