using System.Globalization;
using System.Text.RegularExpressions;

namespace ShopifyCrm.Services;

// Private saved visual diagnostics only; never feed free text into JobTimeline.
public static class VerificationDiagnostics
{
    public static string[] Reasons(MockupCheck check)
    {
        if (check.Passed) return ["No visual failures reported (AI; operator approval required)."];
        var reasons = (check.Failures ?? []).Take(20).Select(Clean).ToArray();
        if (reasons.Length == 0) return ["Saved visual failure reason missing (legacy or malformed check)."];
        return check.Failures!.Length > 20 ? [.. reasons, "Additional legacy reasons omitted (20-reason display limit)."] : reasons;
    }

    private static string Clean(string? value)
    {
        if (value is null) return "Saved visual failure reason missing (legacy or malformed entry).";
        // ponytail: bounded legacy input; known persisted verifier limits are 20 x 500.
        // Hide cut tokens entirely before matching; never expose a truncated credential prefix.
        var cut = value.Length > 4000;
        var text = cut ? value[..4000] : value;
        if (cut) { var end = text.LastIndexOfAny([' ', '\t', '\r', '\n']); text = end < 0 ? "" : text[..end]; }
        if (string.IsNullOrWhiteSpace(text)) return "Saved visual failure reason missing (legacy or malformed entry).";
        // Drop embedded non-whitespace controls rather than splitting signed URLs/credentials.
        text = string.Concat(text.Where(c => char.IsWhiteSpace(c) || (!char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)));
        try
        {
            text = Replace(text, @"(?i)(?:\b[a-z][a-z0-9+.-]*://|\bwww\.|(?<!\w)//)[^\s<>""']+", "[URL redacted]");
            text = Replace(text, @"(?i)\b(?:authorization|proxy-authorization)\b\s*[:=]?\s*(?:(?:bearer|basic)\s+)?[^\s,;]+|\b(?:bearer|basic)\s+(?-i:(?=[A-Za-z0-9+/_=.-]*[0-9+/_=.-])[A-Za-z0-9+/_=.-]{16,})(?!\w)", "[credential redacted]");
            text = Replace(text, @"(?i)\b(?:[\w.-]*(?:token|secret|password|passwd|credential|api[ _-]?key|signature)[\w.-]*|sig|auth)\b[""']?\s*[:=]\s*(?:""[^""]*""|'[^']*'|[^\s,;]+)", "[credential redacted]");
            text = Replace(text, @"(?i)\b(?:sk|shpat|shpca|shppa|shpss)[_-][a-z0-9_-]+\b|\beyJ[a-z0-9_-]+\.[a-z0-9_-]+\.[a-z0-9_-]+\b", "[credential redacted]");
            text = Replace(text, @"(?i)[\w.!#$%&'*+/=?^`{|}~-]+@[\w.-]+", "[email redacted]");
            text = Replace(text, @"(?<!\w)\+?\d[\d\s().-]{5,}\d(?!\w)", "[phone redacted]");
            text = Replace(text, @"\s+", " ").Trim();
        }
        catch (RegexMatchTimeoutException) { return "Saved visual failure reason unavailable (sanitization limit)."; }
        if (text.Length > 500) text = text[..499] + "…";
        if (cut && text.Length < 500) text += "…";
        return string.IsNullOrWhiteSpace(text) ? "Saved visual failure reason missing (legacy or malformed entry)." : text;
    }

    private static string Replace(string text, string pattern, string replacement) =>
        Regex.Replace(text, pattern, replacement, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
}
