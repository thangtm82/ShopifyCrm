using System.Text.Json;

namespace ShopifyCrm.Services;

public sealed class MockupDiagnosticException(string step, string field, string rule, Exception? inner = null,
    long? line = null, long? bytePosition = null, string? matchedTerm = null) : Exception("Mockup validation failed.", inner)
{
    public string? MatchedTerm { get; } = matchedTerm;
    // Independent exact output vocabulary; never echo prompt substrings or mutable policy values.
    internal static string? SafeTerm(string? term) => term is
        "worldwide" or "universal" or "color changing" or "colour changing" or "color adjust" or
        "RGB remote" or "multicolor remote" or "complete set" or "all accessories included" or
        "no tools required" or "no special tools" or "hanging kit" or "anchors" or "cable clips" or
        "thickness" or "weight" or "lifetime" or "waterproof" ? term : null;
    public string Step { get; } = step;
    public string Field { get; } = field;
    public string Rule { get; } = rule;
    public long? Line { get; } = line;
    public long? BytePosition { get; } = bytePosition;
    public static MockupDiagnosticException Json(string step, JsonException error) =>
        new(step, "json", "malformed_json", error, error.LineNumber, error.BytePositionInLine);
}
