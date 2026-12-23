using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ImageMagick;

namespace ShopifyCrm.Services;

// Closed list of supported image codecs, independent of browser preview support.
// Documents/PostScript and unknown formats never enter the image renderer.
public static class SourceImageFormats
{
    public static string? FromExtension(string? extension) => extension?.ToLowerInvariant() switch
    {
        ".png" => "png", ".jpg" or ".jpeg" => "jpg", ".webp" => "webp",
        ".gif" => "gif", ".bmp" => "bmp", ".tif" or ".tiff" => "tiff",
        ".avif" => "avif", ".heic" or ".heif" => "heic", ".svg" => "svg",
        ".ico" => "ico", ".psd" => "psd", _ => null
    };
    public static string? FromMime(string? mime) => mime?.Trim().ToLowerInvariant() switch
    {
        "image/png" => "png", "image/jpeg" or "image/jpg" => "jpg", "image/webp" => "webp",
        "image/gif" => "gif", "image/bmp" or "image/x-ms-bmp" => "bmp", "image/tiff" => "tiff",
        "image/avif" => "avif", "image/heic" or "image/heif" => "heic", "image/svg+xml" => "svg",
        "image/x-icon" or "image/vnd.microsoft.icon" => "ico",
        "image/vnd.adobe.photoshop" or "image/x-photoshop" => "psd", _ => null
    };
    public static string? MimeFor(string? format) => format switch
    {
        "png" => "image/png", "jpg" => "image/jpeg", "webp" => "image/webp",
        "gif" => "image/gif", "bmp" => "image/bmp", "tiff" => "image/tiff",
        "avif" => "image/avif", "heic" => "image/heic", "svg" => "image/svg+xml",
        "ico" => "image/x-icon", "psd" => "image/vnd.adobe.photoshop", _ => null
    };
    public static bool Supported(string? format) => MimeFor(format) != null;
    public static MagickFormat Codec(string format)
    {
        if (Supported(format) && Enum.TryParse<MagickFormat>(format == "jpg" ? "jpeg" : format, true, out var codec))
            return codec;
        throw new MockupDiagnosticException("source-prepare", "source", "unsupported_raster");
    }

    private const string SvgNs = "http://www.w3.org/2000/svg";
    private const string XlinkNs = "http://www.w3.org/1999/xlink";
    private static XmlReaderSettings XmlSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
        MaxCharactersInDocument = SourceConverter.MaxInputBytes, MaxCharactersFromEntities = 0
    };
    public static bool IsSvg(byte[] bytes)
    {
        // XML readers handle BOM, declarations and comments, unlike a prefix regex.
        if (bytes.Length == 0 || bytes.Length > SourceConverter.MaxInputBytes) return false;
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(input, XmlSettings());
            return reader.MoveToContent() == XmlNodeType.Element &&
                reader.LocalName == "svg" && reader.NamespaceURI == SvgNs;
        }
        catch (XmlException) { return false; }
    }

    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "svg", "g", "defs", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon",
        "text", "tspan", "textPath", "title", "desc", "style", "linearGradient", "radialGradient",
        "stop", "clipPath", "mask", "symbol", "use", "pattern", "marker"
    };
    private static readonly Regex Fragment = new(@"^#[A-Za-z_][A-Za-z0-9_.:-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex LocalUrl = new(@"url\(\s*['""]?#[A-Za-z_][A-Za-z0-9_.:-]*['""]?\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static void ValidateCss(string value)
    {
        // No CSS escapes, imports, comments, external/data URLs or other URI schemes.
        var rest = LocalUrl.Replace(value, "");
        if (rest.Contains("url", StringComparison.OrdinalIgnoreCase) ||
            rest.Contains("://", StringComparison.Ordinal) || rest.Contains('@') ||
            rest.Contains('\\') || rest.Contains("/*", StringComparison.Ordinal) ||
            rest.Contains("data:", StringComparison.OrdinalIgnoreCase) ||
            rest.Contains("file:", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsafe SVG reference.");
    }
    private static void ValidateStyle(string value)
    {
        ValidateCss(value);
        // Do not let CSS override the bounded viewport dimensions.
        if (Regex.IsMatch(value, @"(?:^|[;{])\s*(?:width|height|min-width|max-width|min-height|max-height)\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidDataException("Unsupported SVG CSS dimensions.");
    }
    private static double Number(string? value)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : double.NaN;
    private static double Pixels(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return double.NaN;
        var m = Regex.Match(value.Trim(), @"^([0-9]+(?:\.[0-9]+)?|\.[0-9]+)(px|in|cm|mm|pt|pc)?$", RegexOptions.CultureInvariant);
        if (!m.Success) return double.NaN;
        return Number(m.Groups[1].Value) * (m.Groups[2].Value switch
        { "in" => 96, "cm" => 96 / 2.54, "mm" => 96 / 25.4, "pt" => 96 / 72.0, "pc" => 16, _ => 1 });
    }

    // Parse XML with no resolver or DTD, reject active elements and external resources,
    // then rasterize only the sanitized tree with bounded explicit pixel dimensions.
    public static byte[] PrepareSvg(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(input, XmlSettings());
        var doc = XDocument.Load(reader);
        var root = doc.Root;
        if (root == null || root.Name != XName.Get("svg", SvgNs) ||
            doc.DescendantNodes().OfType<XProcessingInstruction>().Any())
            throw new InvalidDataException("Invalid SVG.");
        foreach (var metadata in root.Descendants(XName.Get("metadata", SvgNs)).ToArray()) metadata.Remove();
        var elements = root.DescendantsAndSelf().Take(20001).ToArray();
        if (elements.Length > 20000) throw new InvalidDataException("SVG too complex.");
        var ids = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var e in elements)
        {
            if (e.Name.NamespaceName != SvgNs || !Elements.Contains(e.Name.LocalName) ||
                e.Ancestors().Take(65).Count() > 64 || e.Attributes().Take(129).Count() > 128)
                throw new InvalidDataException("Unsupported SVG element.");
            foreach (var a in e.Attributes().ToArray())
            {
                if (a.IsNamespaceDeclaration) continue;
                // Strip authoring-tool metadata attributes; never allow XML base or foreign href.
                if (a.Name.NamespaceName != "" && a.Name.NamespaceName != XlinkNs)
                {
                    if (a.Name.LocalName is "base" or "href") throw new InvalidDataException("Unsafe SVG reference.");
                    a.Remove(); continue;
                }
                if (a.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                    a.Name.LocalName is "src" or "base" or "data")
                    throw new InvalidDataException("Unsafe SVG attribute.");
                if (a.Name.LocalName == "href")
                {
                    if (!Fragment.IsMatch(a.Value)) throw new InvalidDataException("External SVG reference.");
                }
                else ValidateCss(a.Value);
                if (a.Name.LocalName == "id" && !ids.TryAdd(a.Value, e)) throw new InvalidDataException("Duplicate SVG ID.");
            }
            if (e.Name.LocalName == "style") ValidateStyle(e.Value);
            if (e.Attribute("style") is { } style) ValidateStyle(style.Value);
        }
        // Disallow recursive reference expansion. Local gradient inheritance and single
        // symbol uses remain supported; cycles are rejected before the native decoder.
        foreach (var e in elements)
        {
            var href = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "href");
            var seen = new HashSet<XElement> { e };
            while (href != null)
            {
                if (!ids.TryGetValue(href.Value[1..], out var target) || !seen.Add(target) || seen.Count > 32)
                    throw new InvalidDataException("Invalid SVG reference chain.");
                if (e.Name.LocalName == "use" && target.DescendantsAndSelf().Any(n => n.Name.LocalName == "use"))
                    throw new InvalidDataException("Nested SVG use.");
                href = target.Attributes().FirstOrDefault(a => a.Name.LocalName == "href");
            }
        }
        var w = Pixels((string?)root.Attribute("width"));
        var h = Pixels((string?)root.Attribute("height"));
        var view = ((string?)root.Attribute("viewBox") ?? "").Split(new[] {' ', ',', '\t', '\r', '\n'}, StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
        if (view.Length == 4 && view.All(double.IsFinite) && view[2] > 0 && view[3] > 0)
        {
            if (!(w > 0)) w = h > 0 ? h * view[2] / view[3] : view[2];
            if (!(h > 0)) h = w * view[3] / view[2];
        }
        if (!double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0 || w > 100000 || h > 100000)
            throw new InvalidDataException("Invalid SVG dimensions.");
        if (view.Length == 0)
            root.SetAttributeValue("viewBox", FormattableString.Invariant($"0 0 {w} {h}"));
        else if (view.Length != 4 || !view.All(double.IsFinite) || view[2] <= 0 || view[3] <= 0)
            throw new InvalidDataException("Invalid SVG viewBox.");
        var scale = Math.Min(1, 2048 / Math.Max(w, h));
        root.SetAttributeValue("width", Math.Max(1, Math.Round(w * scale)).ToString(CultureInfo.InvariantCulture));
        root.SetAttributeValue("height", Math.Max(1, Math.Round(h * scale)).ToString(CultureInfo.InvariantCulture));
        return System.Text.Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
    }
}
