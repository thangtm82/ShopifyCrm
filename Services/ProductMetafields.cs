using System.Net.Mail;
using System.Text.Json;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

// Original SignCustomiser submission response, not AI content, display text or reply recipient.
public static class ProductMetafields
{
    private const string EmailFieldId = "026d0692-aed9-4388-9183-60d631ecd3df";
    private const string TitleSuffix = " Logo - Custom LED Neon Sign";

    public static string CustomerEmail(QuoteRecord quote)
    {
        var responses = quote.Responses.Where(x => x.FieldId == EmailFieldId).ToArray();
        if (responses.Length != 1 || responses[0].InputType != "email" || responses[0].Label != "Email")
            throw new InvalidDataException("Missing or ambiguous original customer email response.");
        try
        {
            using var value = JsonDocument.Parse(responses[0].Value);
            if (value.RootElement.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Invalid original customer email response.");
            var email = value.RootElement.GetString();
            ValidateEmail(email);
            return email!;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid original customer email response.", ex); }
    }

    public static void ValidateEmail(string? email)
    {
        // Bare mailbox only. Preserve submitted spelling; reject display names, lists and header injection.
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || email.Any(char.IsWhiteSpace) || email.Any(char.IsControl) ||
            !MailAddress.TryCreate(email, out var address) || address.DisplayName.Length != 0 ||
            !string.Equals(address.Address, email, StringComparison.Ordinal) || !address.Host.Contains('.'))
            throw new InvalidDataException("Invalid original customer email response.");
    }

    public static string LogoName(string title)
    {
        MockupPolicy.ValidateTitle(title);
        return title[..^TitleSuffix.Length];
    }
}
