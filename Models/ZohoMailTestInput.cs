using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

namespace ShopifyCrm.Models;

public sealed class ZohoMailTestInput : IValidatableObject
{
    [Required, EmailAddress] public string RecipientEmail { get; set; } = "";
    [Required] public string ProductName { get; set; } = "";
    [Required, Url] public string ProductUrl { get; set; } = "";
    [Required, Url] public string ProductImageUrl { get; set; } = "";
    [Required] public string SubjectTemplate { get; set; } = "Your {product_name} neon sign is ready to see";
    [Required] public string BodyTemplate { get; set; } = "";
    public bool ConfirmTestSend { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (!ConfirmTestSend)
            yield return new ValidationResult("Confirm test send before sending.", new[] { nameof(ConfirmTestSend) });
        foreach (var value in new[] { RecipientEmail, ProductName, ProductUrl, ProductImageUrl, SubjectTemplate, BodyTemplate })
            if (value?.Contains('\r') == true || value?.Contains('\n') == true)
                yield return new ValidationResult("Input cannot contain CR/LF characters.");
        if (!string.IsNullOrWhiteSpace(SubjectTemplate) && Regex.IsMatch(SubjectTemplate, @"\{(?!product_name\})[A-Za-z][A-Za-z0-9_]*\}"))
            yield return new ValidationResult("Subject contains unresolved placeholder.", new[] { nameof(SubjectTemplate) });
        if (!string.IsNullOrWhiteSpace(BodyTemplate) && Regex.IsMatch(BodyTemplate, @"\{[A-Za-z][A-Za-z0-9_]*\}") && !BodyTemplate.Contains("{customer_name}"))
            yield return new ValidationResult("Body contains unresolved placeholder.", new[] { nameof(BodyTemplate) });
    }
}
