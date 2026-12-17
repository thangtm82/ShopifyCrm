using System.Net.Mail;

namespace ShopifyCrm.Services;

public sealed class FlowTestEmailAllowlist
{
    public const string RejectionCode = "test_email_not_allowed";
    private readonly HashSet<string> allowed;
    private readonly bool enabled;

    public FlowTestEmailAllowlist(IEnumerable<string>? configured, bool enabled = true)
    {
        this.enabled = enabled;
        var values = configured?.ToArray() ?? [];
        allowed = values.Length is > 0 and <= 20
            ? values.Select(Normalize).Where(x => x is not null).Select(x => x!).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        IsConfigured = enabled && values.Length > 0 && allowed.Count == values.Length;
    }

    public bool IsConfigured { get; }

    public bool Allows(string? requested)
    {
        var normalized = Normalize(requested);
        return enabled && normalized is not null && allowed.Contains(normalized);
    }

    private static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        try
        {
            var address = new MailAddress(trimmed);
            return string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase)
                && address.Address.Contains('@', StringComparison.Ordinal)
                ? address.Address
                : null;
        }
        catch (FormatException) { return null; }
    }
}
