using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace ShopifyCrm.Models
{
    public class KlaviyoEmailInfo
    {
        [JsonPropertyName("source")]
        public string? Source { get; set; }

        [JsonPropertyName("sending_provider")]
        public string? SendingProvider { get; set; }

        [JsonPropertyName("direction")]
        public string? Direction { get; set; }

        [Required]
        [JsonPropertyName("flow_id")]
        public string FlowId { get; set; } = string.Empty;

        [Required]
        [JsonPropertyName("message_id")]
        public string MessageId { get; set; } = string.Empty;

        [Required]
        [JsonPropertyName("template_id")]
        public string TemplateId { get; set; } = string.Empty;

        [JsonPropertyName("rfc_message_id")]
        public string? RfcMessageId { get; set; }

        [Required]
        [EmailAddress]
        [JsonPropertyName("from_email")]
        public string FromEmail { get; set; } = string.Empty;

        [JsonPropertyName("from_label")]
        public string? FromLabel { get; set; }

        [Required]
        [EmailAddress]
        [JsonPropertyName("to_email")]
        public string ToEmail { get; set; } = string.Empty;

        [EmailAddress]
        [JsonPropertyName("reply_to_email")]
        public string? ReplyToEmail { get; set; }

        [Required]
        [JsonPropertyName("subject")]
        public string Subject { get; set; } = string.Empty;

        [JsonPropertyName("preview_text")]
        public string? PreviewText { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; } = "pending_confirmation";
    }
}
