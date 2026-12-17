using System.Text.Json;
using ShopifyCrm.Services;

static void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
}

var plan = new MockupPlan("ready", "OFF proof", "ON scene", 30, "office", "room", "none", "",
    "Test Logo - Custom LED Neon Sign", "description", "OFF alt", "ON alt")
    { SizeGuidePrompt = "Isolate the sign." };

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

var prompt = MockupPolicy.SizeGuideGenerationPrompt(plan);
Check(prompt.StartsWith(plan.SizeGuidePrompt!), "Stored size guide prompt is used");
foreach (var requirement in new[] { "Image 2", "1024x1024", "transparent PNG", "#000000", "No measurements" })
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

Console.WriteLine("Size guide policy and product-pair checks passed.");
