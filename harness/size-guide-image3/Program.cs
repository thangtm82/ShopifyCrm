using System.Text;
using ImageMagick;
using ShopifyCrm.Models;
using System.Text.Json;
using ShopifyCrm.Services;

static void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
}

var plan = new MockupPlan("ready", "OFF proof", "ON scene", 30, "office", "room", "none", "",
    "Test Logo - Custom LED Neon Sign", "description", "OFF alt", "ON alt");

var doc = new MockupDocument
{
    Plan = plan,
    Attempts =
    [
        new() { Image = 1, Key = "off", CreatedAt = DateTime.UtcNow, Check = new(true, 100, []) },
        new() { Image = 2, Key = "on", CreatedAt = DateTime.UtcNow }
    ],
    SizeGuide = new("generated", "guide"),
    Product = new() { ImageKeys = ["off", "on"] }
};

var prompt = MockupPolicy.SizeGuideGenerationPrompt();
foreach (var requirement in new[] { "Image 2", "1024x1024", "opaque pure black", "#000000", "No transparency", "checkerboard", "No measurements" })
    Check(prompt.Contains(requirement, StringComparison.Ordinal), $"Missing prompt requirement: {requirement}");
Check(MockupPolicy.ImageCount == 2 && MockupPolicy.PlanImageCount(plan) == 2, "Two Shopify slots");
Check(QuoteWorkflow.AllImagesReady(doc), "Verified slot 1 and unchecked slot 2 remain sufficient for the gallery");
Check(ProductRetryPolicy.HasSelectedPair(doc), "Local guide cannot change the selected Shopify pair");
var restored = JsonSerializer.Deserialize<MockupDocument>(JsonSerializer.Serialize(doc, MockupPolicy.Json), MockupPolicy.Json)!;
Check(restored.SizeGuide is { State: "generated", Key: "guide" }, "Local guide checkpoint persists");
Check(restored.Product!.ImageKeys.SequenceEqual(new[] { "off", "on" }), "Product keys remain unchanged after roundtrip");
restored.Product.ImageKeys = ["off", "on", "guide"];
Check(!ProductRetryPolicy.HasSelectedPair(restored), "Reject a guide included as a third product key");
restored.Product.ImageKeys = ["off", "guide"];
Check(!ProductRetryPolicy.HasSelectedPair(restored), "Reject a guide substituted for slot 2");
restored.Product.ImageKeys = ["off", "on"];
restored.SizeGuide = new("failed", Reason: "invalid_output_or_source");
Check(ProductRetryPolicy.HasSelectedPair(restored), "Optional guide failure preserves gallery pair");
restored.SizeGuide = null;
Check(ProductRetryPolicy.HasSelectedPair(restored), "Historical pair with no local guide still works");
Check(MockupPolicy.HasLegacyImages(plan with { Image3Prompt = "old gallery slot" }), "Historical slot 3 remains legacy");
Check(!MockupPolicy.HasLegacyImages(plan), "New size guide does not become a legacy slot");

Check(ShopifyGraphQL.SizeGuideFileName("gid://shopify/Product/12345") == "12345.png", "Deterministic Shopify filename");
foreach (var logoType in new[] { "text", "custom" })
{
    var classified = plan with { LogoType = logoType };
    Check(classified.Content().LogoType == logoType, "LogoType exposed on mockup content");
    Check(JsonSerializer.Deserialize<MockupPlan>(JsonSerializer.Serialize(classified, MockupPolicy.Json), MockupPolicy.Json)?.LogoType == logoType, "LogoType persists");
}
Console.WriteLine("Size guide policy and product-pair checks passed.");

var textVariants = ProductPricingPolicy.GetVariants("text");
Check(textVariants.Count == 10, "Ten text sizes");
Check(textVariants["25in | 65cm"] == (167m, "SIZE-25"), "Text size price SKU mapping");
Check(textVariants["71in | 180cm"].Price == 518m, "Text largest size");
Check(!textVariants.ContainsKey("24in | 61cm"), "No custom-only sizes in text");
Check(ProductPricingPolicy.GetVariants("custom")["30in | 75cm"].Price == 379m, "Custom price unchanged");
Check(textVariants["30in | 75cm"].Price == 180m, "Text price selected");
Check(ReferenceEquals(ProductPricingPolicy.GetVariants(null), ProductPricingPolicy.CustomSizeVariants), "Legacy fallback");

foreach (var size in new[] { 25, 45, 55, 71 })
{
    var notes = MockupPolicy.WithClassifiedSize($"[CNS-REQUESTEDSIZE] {size}\nCustomer notes", "text");
    Check(MockupPolicy.ExpectedSize(notes) == size, "Text size pinned without custom rounding");
    Check(ProductPricingPolicy.GetSupportedSizes("text").Contains(size), "Text size supported");
}
Check(MockupPolicy.ParseRequestedSize("25 in") == 25m, "Raw requested size preserved");
Check(MockupPolicy.ExpectedSize(MockupPolicy.WithClassifiedSize("[CNS-REQUESTEDSIZE] 45\n", "custom")) == 47, "Custom nearest size");
Check(ProductPricingPolicy.GetSizeLabel("text", 50) == "50in | 125cm", "Text centimeter label");

 // No provider calls: exercise eligibility, decoding and normalized PNG bytes.
var svg = Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" width="128" height="128"><rect x="10" y="10" width="100" height="100" fill="#123456"/></svg>""");
foreach (var ext in new[] { "png", "jpg", "jpeg", "webp", "gif", "bmp", "tif", "tiff", "avif", "heic", "heif", "svg", "ico", "psd" })
{
    var sourceFile = new QuoteFileRecord { Kind = "customer_upload", OriginalFilename = $"logo.{ext}", Url = $"https://example.invalid/logo.{ext}" };
    Check(MockupPolicy.Eligible(sourceFile), $"Supported source: {ext}");
}
var svgFile = new QuoteFileRecord { Kind = "customer_upload", OriginalFilename = "logo.svg", Url = "https://example.invalid/logo.svg" };
Check(QuoteListDisplay.ImageUrl(svgFile) == null, "Raw SVG is not a browser preview");
Check(SourceConverter.Sniff(svg, null) == "svg", "SVG detected from content");
Check(SourceConverter.Sniff(SourcePreprocessor.Prepare(svg, "svg").Png, null) == "png", "SVG normalized to PNG");
using (var sample = new MagickImage(MagickColors.Blue, 128, 128))
    foreach (var format in new[] { "png", "jpg", "webp", "gif", "bmp", "tiff", "ico", "psd" })
    {
        var input = sample.ToByteArray(SourceImageFormats.Codec(format));
        Check(SourceConverter.Sniff(input, null) == format, $"Sniff {format}");
        Check(SourceConverter.Sniff(SourcePreprocessor.Prepare(input, format).Png, null) == "png", $"Decode {format}");
    }
void RejectSource(byte[] bytes, string expected, string rule)
{
    try { SourcePreprocessor.Prepare(bytes, expected); }
    catch (MockupDiagnosticException ex) when (ex.Rule == rule) { return; }
    throw new InvalidOperationException("Expected source rejection: " + rule);
}
RejectSource(svg, "png", "source_format_mismatch");
RejectSource(Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100"><use href="https://example.invalid/logo.svg#x"/></svg>"""), "svg", "unsafe_svg");
RejectSource(Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100"><script>bad()</script></svg>"""), "svg", "unsafe_svg");
RejectSource(Encoding.UTF8.GetBytes("""<!DOCTYPE svg [<!ENTITY x "bad">]><svg xmlns="http://www.w3.org/2000/svg" width="100" height="100"/>"""), "svg", "unsupported_raster");
RejectSource(Encoding.ASCII.GetBytes("%PDF-1.7"), "pdf", "unsupported_raster");
Console.WriteLine("Expanded source image format checks passed.");
