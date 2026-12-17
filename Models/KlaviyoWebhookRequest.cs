using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace ShopifyCrm.Models
{
    public class KlaviyoWebhookRequest
    {
        [Required]
        [JsonPropertyName("event")]
        public string Event { get; set; } = string.Empty;

        [JsonPropertyName("source")]
        public string? Source { get; set; }

        [JsonPropertyName("metric_id")]
        public string? MetricId { get; set; }

        [JsonPropertyName("metric_name")]
        public string? MetricName { get; set; }

        [Required]
        [JsonPropertyName("thread_id")]
        public string ThreadId { get; set; } = string.Empty;

        [Required]
        [RegularExpression(@"^[0-9]+$")]
        [JsonPropertyName("product_id")]
        public string ProductId { get; set; } = string.Empty;

        [Required]
        [EmailAddress]
        [JsonPropertyName("customer_email")]
        public string CustomerEmail { get; set; } = string.Empty;

        [JsonPropertyName("first_name")]
        public string? FirstName { get; set; }

        [JsonPropertyName("logo_name")]
        public string? LogoName { get; set; }

        [Required]
        [Url]
        [JsonPropertyName("listing_url")]
        public string ListingUrl { get; set; } = string.Empty;

        [JsonPropertyName("image_url")]
        public string? ImageUrl { get; set; }

        [Required]
        [JsonPropertyName("email")]
        public KlaviyoEmailInfo Email { get; set; } = null!;
    }
}
