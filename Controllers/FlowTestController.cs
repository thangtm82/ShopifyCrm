using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;
using ShopifyCrm.Services;

namespace ShopifyCrm.Controllers;

[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class FlowTestController(
    ZohoMailSender sender,
    IConfiguration config,
    ZohoConversationPoller poller,
    ConversationOrchestrator orchestrator,
    IQuoteMockupRevisionFlow mockups,
    ZohoReplyDelivery replies,
    CrmDbContext db,
    FlowTestEmailAllowlist testEmails) : Controller
{
    private FlowTestHarnessPort? HarnessPort { get; }

    private FlowTestController(CrmDbContext db, IConfiguration config, FlowTestHarnessPort? harnessPort, FlowTestEmailAllowlist? testEmails)
        : this(null!, config, null!, null!, null!, null!, db, testEmails ?? new FlowTestEmailAllowlist(null)) => HarnessPort = harnessPort;

    public static FlowTestController CreateHarness(CrmDbContext db, IConfiguration config, FlowTestHarnessPort? harnessPort, FlowTestEmailAllowlist? testEmails = null) =>
        new(db, config, harnessPort, testEmails);
    [HttpGet]
    public async Task<IActionResult> Index(long? messageId = null, long? revisionId = null, long? deliveryId = null, CancellationToken ct = default)
    {
        if (!LocalOnly()) return Forbid();
        var latest = await db.ZohoConversationMessages
            .Include(x => x.Conversation).Include(x => x.Analysis)
            .OrderByDescending(x => x.ReceivedAt).Take(20).ToListAsync(ct);
        var conversationIds = latest.Select(x => x.ConversationId).Distinct().ToArray();
        var reminders = await db.ReminderDeliveries.Where(x => conversationIds.Contains(x.ConversationId))
            .OrderBy(x => x.Stage).ToListAsync(ct);
        var revisions = await db.MockupRevisions.Where(x => conversationIds.Contains(x.ConversationId)).ToListAsync(ct);
        var deliveries = await db.ReplyDeliveries.Where(x => conversationIds.Contains(x.ConversationId)).ToListAsync(ct);
        var steps = new List<FlowTestStep>
        {
            new("Send initial product link", "Pending", null, null, null),
            new("Poll inbound", latest.Count > 0 ? "Passed" : "Pending", latest.Count > 0 ? $"inbound={latest.Count}" : null, null, null),
            new("Select conversation / message", latest.Count > 0 ? "Passed" : "Pending", latest.Count > 0 ? $"messageId={latest[0].Id}; threadId={latest[0].Conversation.ThreadId}; conversationId={latest[0].ConversationId}" : null, null, null),
            new("Analyze Intent", latest.Any(x => x.Analysis is not null) ? "Passed" : "Pending", latest.FirstOrDefault(x => x.Analysis is not null)?.Analysis?.Reason, null, latest.FirstOrDefault(x => x.Analysis is not null)?.Id),
            new("Decision Engine outputs", latest.FirstOrDefault(x => x.Analysis is not null) is { } analyzed ? "Unavailable" : "Pending", latest.FirstOrDefault(x => x.Analysis is not null)?.Analysis is { } a ? $"intent={a.Intent}; confidence={a.Confidence}; manualReview={a.NeedsHumanReview}; decision=Unavailable (not persisted); createMockup=Unavailable (not persisted); updateProduct=Unavailable (not persisted); updateTechnicalDrawing=Unavailable (not persisted)" : "Unavailable (not persisted)", null, null),
            new("Execute action", revisions.Count > 0 ? "Passed" : "Pending", revisions.Count > 0 ? string.Join("; ", revisions.Select(x => $"revisionId={x.Id}; state={x.State}")) : null, null, null, revisions.Count > 0 ? "Unavailable (not persisted)" : null, revisions.Count > 0 ? string.Join("; ", revisions.Select(x => x.State.ToString())) : null),
            new("Send same-thread reply", deliveries.Count > 0 ? "Passed" : "Pending", deliveries.Count > 0 ? string.Join("; ", deliveries.Select(x => $"deliveryId={x.Id}; state={x.State}")) : null, null, null, deliveries.Count > 0 ? "Unavailable (not persisted)" : null, deliveries.Count > 0 ? string.Join("; ", deliveries.Select(x => x.State.ToString())) : null),
            new("Repeat or terminal", reminders.Count > 0 ? "Passed" : "Pending", reminders.Count > 0 ? string.Join("; ", reminders.Select(x => $"stage={x.Stage} — timing unavailable; state={x.State}")) : "Terminal state=Unavailable (not persisted); reminders=None", null, null)
        };
        var readback = TempData["FlowTestReadback"] as string;
        var selected = readback is null ? null : JsonSerializer.Deserialize<FlowTestReadback>(readback);
        if (selected is not null && selected.StepIndex >= 0 && selected.StepIndex < steps.Count) steps[selected.StepIndex] = steps[selected.StepIndex] with { Status = selected.Status, Output = selected.Output, Error = selected.Error, ErrorCategory = selected.ErrorCategory, EntityId = selected.EntityId, BeforeState = selected.BeforeState, AfterState = selected.AfterState };
        return View(new FlowTestInput { RecentMessages = latest, Reminders = reminders, Steps = steps, Result = selected?.Result, SelectedMessageId = messageId, SelectedRevisionId = revisionId, SelectedDeliveryId = deliveryId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Send(FlowTestInput input, CancellationToken ct)
    {
        if (!LocalOnly()) return Forbid();
        if (!ModelState.IsValid)
        {
            // Keep submitted values and any readback selection visible; no DB call on invalid input.
            return View(input with
            {
                Result = input.Result ?? "validation_failed",
                Steps = input.Steps,
                RecentMessages = input.RecentMessages,
                Reminders = input.Reminders
            });
        }
        if (!testEmails.Allows(input.CustomerEmail))
            return View(input with { Result = FlowTestEmailAllowlist.RejectionCode });
        var result = HarnessPort is not null
            ? await HarnessPort.SendAsync(input, ct)
            : await sender.SendTestAsync(input.CustomerEmail, input.ProductName, input.ProductUrl,
                input.ImageUrl, "Your {product_name} neon sign is ready to see", "", ct);
        TempData["FlowTestReadback"] = JsonSerializer.Serialize(new FlowTestReadback(0, result.Success ? "Passed" : "Failed", result.Success ? "sent" : null, result.Success ? null : "send_failed", null, result.Success ? "sent" : $"failed:{result.FailureCode ?? "unknown"}"));
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Polling(bool enabled)
    {
        if (!LocalOnly()) return Forbid();
        return Json(new { action = "polling", enabled });
    }

    [HttpGet]
    public IActionResult Status() => LocalOnly() ? Json(new { polling = config.GetValue<bool>("QuotesUi:PollingEnabled"), status = "local-only" }) : Forbid();

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Action(string action, long? messageId = null, long? revisionId = null,
        long? deliveryId = null, string? recipientEmail = null, CancellationToken ct = default)
    {
        if (!LocalOnly()) return Forbid();
        if (string.IsNullOrWhiteSpace(action)) return BadRequest(new { error = "action_required" });
        bool browser = !Request.Headers.Accept.Any(x => x?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true);
        IActionResult Readback(FlowTestReadback r, long? id = null) { r = r with { ErrorCategory = r.ErrorCategory ?? (r.Error is null ? null : r.Result switch { "reply" => "delivery", "mockup" => "execution", "inbound" => "polling", "analyze" => "analysis", _ => "action" }) }; if (!browser) return Json(r); TempData["FlowTestReadback"] = JsonSerializer.Serialize(r); return CreateBrowserReadback(id ?? messageId, revisionId, deliveryId); }
        if (action.Trim().Equals("reply", StringComparison.OrdinalIgnoreCase) && !testEmails.Allows(recipientEmail))
            return Readback(new FlowTestReadback(6, "Failed", null, FlowTestEmailAllowlist.RejectionCode, deliveryId, action), deliveryId);
        if (HarnessPort is not null)
        {
            var test = await HarnessPort.ExecuteAsync(action, messageId, revisionId, deliveryId, ct);
            return Readback(test, test.EntityId);
        }
        switch (action.Trim().ToLowerInvariant())
        {
            case "inbound":
            {
                var poll = await poller.PollOnceDetailedAsync(ct);
                return Readback(new FlowTestReadback(1, poll.Errors == 0 ? "Passed" : "Failed", $"imported={poll.Inserted}; providerRows={poll.ProviderRows}; duplicates={poll.Duplicates}", poll.Errors == 0 ? null : $"errors={poll.Errors}", null, action));
            }
            case "analyze" when messageId is > 0:
            {
                var message = await db.ZohoConversationMessages.Include(x => x.Conversation)
                    .SingleOrDefaultAsync(x => x.Id == messageId.Value, ct);
                if (message is null) return NotFound(new { error = "message_not_found" });
                var outcome = await orchestrator.ProcessAsync(message, ct);
                return Readback(new FlowTestReadback(3, outcome == ConversationProcessOutcome.Processed ? "Passed" : "Pending", $"outcome={outcome}; messageId={messageId}; state={message.State}", null, messageId, action), messageId);
            }
            case "mockup" when revisionId is > 0:
            {
                var revision = await db.MockupRevisions.SingleOrDefaultAsync(x => x.Id == revisionId.Value, ct);
                if (revision is null) return NotFound(new { error = "revision_not_found" });
                var ran = await mockups.ExecuteAsync(revision, ct);
                return Readback(new FlowTestReadback(5, ran ? "Passed" : "Failed", ran ? $"revisionId={revisionId}; state={revision.State}" : null, ran ? null : "execution_failed", revisionId, action));
            }
            case "reply" when deliveryId is > 0:
            {
                var delivery = await db.ReplyDeliveries.SingleOrDefaultAsync(x => x.Id == deliveryId.Value, ct);
                var persistedRecipient = delivery?.RecipientEmail;
                if (delivery is null || !testEmails.Allows(persistedRecipient) ||
                    (recipientEmail is not null && !string.Equals(persistedRecipient, recipientEmail.Trim(), StringComparison.OrdinalIgnoreCase)))
                    return Readback(new FlowTestReadback(6, "Failed", null, FlowTestEmailAllowlist.RejectionCode, deliveryId, action), deliveryId);
                var state = await replies.SendAsync(delivery, ct);
                return Readback(new FlowTestReadback(6, state == DeliveryState.Sent ? "Passed" : "Failed", $"deliveryId={deliveryId}; state={state}", state == DeliveryState.Sent ? null : "delivery_failed", deliveryId, action));
            }
            case "analyze": return BadRequest(new { error = "message_id_required" });
            case "mockup": return BadRequest(new { error = "revision_id_required" });
            case "reply": return BadRequest(new { error = "delivery_id_required" });
            default: return BadRequest(new { error = "unsupported_action" });
        }
    }

    private IActionResult CreateBrowserReadback(long? messageId, long? revisionId, long? deliveryId) => RedirectToAction(nameof(Index), new { messageId, revisionId, deliveryId });

    private bool LocalOnly() => config.GetValue<bool>("QuotesUi:LocalDevelopmentOnly") &&
        HttpContext.Connection.RemoteIpAddress is { } ip && System.Net.IPAddress.IsLoopback(ip);
}

public sealed record FlowTestInput
{
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.EmailAddress] public string CustomerEmail { get; init; } = "";
    [System.ComponentModel.DataAnnotations.Required] public string ProductName { get; init; } = "";
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.Url] public string ProductUrl { get; init; } = "";
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.Url] public string ImageUrl { get; init; } = "";
    public string? Result { get; init; }
    public long? SelectedMessageId { get; init; }
    public long? SelectedRevisionId { get; init; }
    public long? SelectedDeliveryId { get; init; }
    public IReadOnlyList<ZohoConversationMessage> RecentMessages { get; init; } = [];
    public IReadOnlyList<ReminderDelivery> Reminders { get; init; } = [];
    public IReadOnlyList<FlowTestStep> Steps { get; init; } = [];
}

public sealed record FlowTestStep(string Name, string Status, string? Output, string? Error, long? EntityId, string? BeforeState = "Unavailable (not persisted)", string? AfterState = "Unavailable (not persisted)", string? ErrorCategory = null);
public sealed record FlowTestReadback(int StepIndex, string Status, string? Output, string? Error, long? EntityId, string Result, string? BeforeState = "Unavailable (not persisted)", string? AfterState = "Unavailable (not persisted)", string? ErrorCategory = null);
public sealed record FlowTestHarnessPort(Func<string, long?, long?, long?, CancellationToken, Task<FlowTestReadback>> ExecuteAsync, Func<FlowTestInput, CancellationToken, Task<ZohoMailResult>> SendAsync);
