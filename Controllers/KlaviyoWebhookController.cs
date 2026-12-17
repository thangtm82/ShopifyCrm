using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using ShopifyCrm.Models;

namespace ShopifyCrm.Controllers;

[ApiController]
[Route("api/klaviyowebhook")]
public class KlaviyoWebhookController : ControllerBase
{
    private readonly ILogger<KlaviyoWebhookController> _logger;
    private readonly IConfiguration _configuration;

    public KlaviyoWebhookController(
        ILogger<KlaviyoWebhookController> logger,
        IConfiguration configuration)
    {
        _logger = logger;
        _configuration = configuration;
    }

    [HttpPost]
    [Consumes("application/json")]
    [RequestSizeLimit(262144)]
    public IActionResult ReceiveWebhook(
        [FromBody] KlaviyoWebhookRequest request)
    {
        // 1. Validate Webhook Secret
        var expectedSecret =
            _configuration["Klaviyo:WebhookSecret"];

        var receivedSecret =
            Request.Headers["X-Webhook-Secret"].ToString();

        if (string.IsNullOrWhiteSpace(expectedSecret))
        {
            _logger.LogError(
                "Klaviyo Webhook Secret is not configured.");

            return StatusCode(500, new
            {
                success = false,
                message = "Webhook configuration error"
            });
        }

        if (!CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expectedSecret),
            Encoding.UTF8.GetBytes(receivedSecret)))
        {
            return Unauthorized(new
            {
                success = false,
                message = "Invalid webhook secret"
            });
        }

        // 2. Validate event
        if (request.Event != "newthreadcreation")
        {
            return BadRequest(new
            {
                success = false,
                message = "Unsupported webhook event"
            });
        }

        // 3. Validate Thread ID
        if (request.ThreadId != request.ProductId)
        {
            return BadRequest(new
            {
                success = false,
                message = "Thread ID must match Product ID"
            });
        }

        // 4. Validate customer email
        if (!string.Equals(
            request.CustomerEmail.Trim(),
            request.Email.ToEmail.Trim(),
            StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                success = false,
                message = "Customer email does not match recipient"
            });
        }

        // 5. Read Klaviyo Flow ID from header
        var headerFlowId =
            Request.Headers["X-Klaviyo-Flow-ID"].ToString();

        if (!string.IsNullOrEmpty(headerFlowId)
            && headerFlowId != request.Email.FlowId)
        {
            return BadRequest(new
            {
                success = false,
                message = "Flow ID mismatch"
            });
        }

        // 6. Get thread information
        var threadId = request.ThreadId;
        var productId = request.ProductId;
        var customerEmail = request.CustomerEmail;
        var firstName = request.FirstName;
        var logoName = request.LogoName;
        var listingUrl = request.ListingUrl;
        var imageUrl = request.ImageUrl;

        // 7. Get email information
        var flowId = request.Email.FlowId;
        var messageId = request.Email.MessageId;
        var templateId = request.Email.TemplateId;
        var rfcMessageId = request.Email.RfcMessageId;

        var fromEmail = request.Email.FromEmail;
        var toEmail = request.Email.ToEmail;
        var replyToEmail = request.Email.ReplyToEmail;
        var subject = request.Email.Subject;
        var previewText = request.Email.PreviewText;

        var receivedAt = DateTimeOffset.UtcNow;

        // 8. Log webhook metadata
        _logger.LogInformation(
            "Klaviyo webhook received. " +
            "Event: {Event}, " +
            "ThreadId: {ThreadId}, " +
            "ProductId: {ProductId}, " +
            "FlowId: {FlowId}, " +
            "MessageId: {MessageId}, " +
            "TemplateId: {TemplateId}",
            request.Event,
            threadId,
            productId,
            flowId,
            messageId,
            templateId);

        // 9. Prepare thread data
        var thread = new
        {
            thread_id = threadId,
            product_id = productId,
            customer_email = customerEmail,
            first_name = firstName,
            logo_name = logoName,
            listing_url = listingUrl,
            image_url = imageUrl,

            status = "PENDING_EMAIL_CONFIRMATION",

            received_at = receivedAt,

            email = new
            {
                source = "klaviyo",
                sending_provider = "klaviyo",
                direction = "outbound",

                flow_id = flowId,
                klaviyo_message_id = messageId,
                template_id = templateId,
                rfc_message_id = rfcMessageId,

                from_email = fromEmail,
                from_label = request.Email.FromLabel,
                to_email = toEmail,
                reply_to_email = replyToEmail,

                subject = subject,
                preview_text = previewText,

                body_html = (string?)null,
                body_text = (string?)null,

                status = "pending_confirmation",
                sent_at = (DateTimeOffset?)null
            }
        };

        // 10. TODO: Process thread
        // Check Product ID in database
        // Create thread if it does not exist
        // Get email content from Klaviyo API
        // Confirm Received Email event
        // Save email information
        // Start tracking customer replies

        // 11. Return response to Klaviyo
        return Ok(new
        {
            success = true,
            message = "Webhook received successfully",
            event_name = request.Event,
            thread_id = threadId,
            product_id = productId,
            status = thread.status,
            received_at = receivedAt
        });
    }
}
