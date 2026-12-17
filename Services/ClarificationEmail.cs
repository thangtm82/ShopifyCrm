using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed class ClarificationEmailOptions
{
    public string CustomerServicesEmail { get; set; } = "";
    public string CC { get; set; } = "";
    public string From { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    public void Validate()
    {
        ValidateMailbox(CustomerServicesEmail, "CustomerServicesEmail");
        if (!string.IsNullOrWhiteSpace(CC)) ValidateMailbox(CC, "CC");
        ValidateMailbox(From, "From");
        if (string.IsNullOrWhiteSpace(Host) || Host.Any(char.IsWhiteSpace) || Host.Any(char.IsControl) ||
            Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
            throw new InvalidOperationException("ClarificationEmail requires SMTP Host, Port (1-65535), Username and Password; STARTTLS is mandatory.");
    }
    private static void ValidateMailbox(string value, string key)
    {
        try { ProductMetafields.ValidateEmail(value); }
        catch (InvalidDataException) { throw new InvalidOperationException($"ClarificationEmail:{key} requires one bare mailbox; no customer fallback."); }
    }
}

// Job document is the outbox: Pending is committed with Clarification, then revision CAS claims once.
public sealed class ClarificationEmailDelivery
{
    public string State { get; set; } = "Pending";
    // null means legacy clarification; image_attempts_exhausted selects failure notice.
    public string? Reason { get; set; }
    public DateTime? AttemptedAt { get; set; }
    public DateTime? SentAt { get; set; }
}

public interface IClarificationEmailSender
{
    Task SendAsync(MailMessage message, ClarificationEmailOptions options, CancellationToken ct);
}

public sealed class SmtpClarificationEmailSender : IClarificationEmailSender
{
    public async Task SendAsync(MailMessage message, ClarificationEmailOptions options, CancellationToken ct)
    {
        using var smtp = new SmtpClient(options.Host, options.Port)
        {
            EnableSsl = true, UseDefaultCredentials = false,
            Credentials = new NetworkCredential(options.Username, options.Password),
            DeliveryMethod = SmtpDeliveryMethod.Network
        };
        await smtp.SendMailAsync(message, ct);
    }
}

public sealed class ClarificationEmail(CrmDbContext db, ClarificationEmailOptions options, ILogger<ClarificationEmail> log, IClarificationEmailSender? sender = null)
{
    private readonly IClarificationEmailSender sender = sender ?? new SmtpClarificationEmailSender();

    public async Task DispatchPendingAsync(CancellationToken ct, long? jobId = null, bool automatic = true)
    {
        // No tracking: must never clear/modify another caller's unsaved clarification.
        // jsonb containment filters before LIMIT: legacy/Sent/InFlight cannot starve Pending work.
        var candidates = db.QuoteMockups.AsNoTracking();
        if (automatic) candidates = MockupPolicy.AutoEligibleJobs(candidates, DateTime.UtcNow);
        var jobs = await candidates.Where(x =>
                (x.State == "Clarification" ||
                    (x.State == "NeedsReview" && EF.Functions.JsonContains(x.Document, "{\"clarificationEmail\":{\"reason\":\"image_attempts_exhausted\"}}"))) &&
                EF.Functions.JsonContains(x.Document, "{\"clarificationEmail\":{\"state\":\"Pending\"}}") &&
                (!jobId.HasValue || x.Id == jobId.Value))
            .OrderBy(x => x.Id).Take(40).ToListAsync(ct);
        foreach (var job in jobs)
        {
            try
            {
                // Earlier SMTP calls can outlive the selection window. Manual delivery stays explicit.
                if (automatic && !await MockupPolicy.AutoEligibleJobs(db.QuoteMockups.AsNoTracking(), DateTime.UtcNow)
                    .AnyAsync(x => x.Id == job.Id, ct)) continue;
                await DispatchAsync(job, ct);
            }
            catch (Exception ex)
            {
                // Includes cancellation during SMTP or acknowledgement; log original exactly once.
                log.LogError(ex, "Clarification email failed for quote {QuoteId}, job {JobId}, state {State}, step {Step}; clarification retained. Inspect delivery state before retry; InFlight must not be resent automatically.", job.QuoteRecordId, job.Id, job.State, "clarification-email");
                if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
            }
        }
    }

    private async Task DispatchAsync(QuoteMockup job, CancellationToken ct)
    {
        var doc = JsonSerializer.Deserialize<MockupDocument>(job.Document, MockupPolicy.Json) ?? throw new InvalidDataException("Missing job.");
        // Only new planning explicitly queues delivery. Never backfill historical clarifications.
        if (doc.ClarificationEmail is not { State: "Pending" } delivery) return;
        options.Validate(); // Missing config leaves committed Pending available after configuration fix.
        job.Quote = await db.Quotes.AsNoTracking().Include(x => x.Responses)
            .SingleAsync(x => x.Id == job.QuoteRecordId, ct);
        using var message = CreateMessage(options, job, doc);
        ct.ThrowIfCancellationRequested();
        delivery.State = "InFlight";
        delivery.AttemptedAt = DateTime.UtcNow;
        var document = JsonSerializer.Serialize(doc, MockupPolicy.Json);
        // No lease/reclaim: SMTP cannot provide exactly-once delivery after ambiguous failures.
        var claimed = await db.QuoteMockups.Where(x => x.Id == job.Id && (x.State == "Clarification" || x.State == "NeedsReview") && x.Revision == job.Revision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Document, document).SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
                .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
        if (claimed != 1) return;
        await DispatchClaimedAsync(delivery, message, ct,
            send: () => sender.SendAsync(message, options, ct),
            acknowledge: async () =>
            {
                var sentDocument = JsonSerializer.Serialize(doc, MockupPolicy.Json);
                var saved = await db.QuoteMockups.Where(x => x.Id == job.Id && (x.State == "Clarification" || x.State == "NeedsReview") && x.Revision == job.Revision + 1)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Document, sentDocument).SetProperty(x => x.UpdatedAt, DateTime.UtcNow)
                        .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
                if (saved != 1) throw new DbUpdateConcurrencyException("Clarification email sent; delivery acknowledgement conflicted. Reconcile manually; do not resend.");
            });
        log.LogInformation("Clarification email sent for quote {QuoteId}, job {JobId}.", job.QuoteRecordId, job.Id);
    }

    public static async Task DispatchClaimedAsync(ClarificationEmailDelivery delivery, MailMessage message, CancellationToken ct, Func<Task> send, Func<Task> acknowledge)
    {
        await send();
        ct.ThrowIfCancellationRequested();
        delivery.State = "Sent";
        delivery.SentAt = DateTime.UtcNow;
        await acknowledge();
    }

    public static MailMessage CreateMessage(ClarificationEmailOptions options, QuoteMockup job, MockupDocument doc)
    {
        options.Validate();
        if (job.Id <= 0 || job.QuoteRecordId <= 0) throw new InvalidDataException("Missing identifiers.");
        var failure = doc.ClarificationEmail?.Reason == "image_attempts_exhausted";
        var plan = doc.Plan;
        if (!failure && (job.State != "Clarification" || plan is not { Status: "clarification" } || string.IsNullOrWhiteSpace(plan.ClarificationQuestion)))
            throw new InvalidDataException("Missing clarification question or identifiers.");
        var customerEmail = "Not available (missing or invalid customer email)";
        if (job.Quote is { } quote && quote.Id == job.QuoteRecordId)
        {
            try { customerEmail = ProductMetafields.CustomerEmail(quote); }
            catch (InvalidDataException) { } // Missing/ambiguous customer data must not suppress the support question.
        }
        // SourceUrl is the original customer upload persisted at enqueue, never an attempt/artifact URL.
        // Link only: no attachment download or generated mockup fallback. Keep context on one line.
        var logo = MockupPolicy.SafeUrl(doc.SourceUrl) && !doc.SourceUrl.Any(char.IsWhiteSpace)
            ? doc.SourceUrl : "Not available (missing or invalid original upload URL)";
        // Plain text preserves actual question; no HTML interpretation or invented CRM links.
        var body = failure
            ? FailureBody(job, doc, customerEmail, logo)
            : $"Customer Services: mockup requires clarification.\n\nEmail: {customerEmail}\nLogo: {logo}\n\nQuote ID: {job.QuoteRecordId}\nJob ID: {job.Id}\n\n{plan!.ClarificationQuestion}";
        var message = new MailMessage(options.From, options.CustomerServicesEmail)
        {
            Subject = failure ? $"Mockup image verification failed after 3 attempts — quote {job.QuoteRecordId}, job {job.Id}" : $"Mockup clarification required — quote {job.QuoteRecordId}, job {job.Id}",
            Body = body,
            IsBodyHtml = false, SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8
        };
        if (!string.IsNullOrWhiteSpace(options.CC)) message.CC.Add(options.CC);
        return message;
    }

    private static bool ContainsSensitiveMarker(string value) => value.Contains("secret", StringComparison.OrdinalIgnoreCase) || value.Contains("token", StringComparison.OrdinalIgnoreCase) || value.Contains("password", StringComparison.OrdinalIgnoreCase);

    private static string FailureBody(QuoteMockup job, MockupDocument doc, string customerEmail, string logo)
    {
        var reasons = doc.Attempts.Where(x => x.Image == 1 && x.Check is { Passed: false })
            .SelectMany(x => x.Check!.Failures ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x) && !ContainsSensitiveMarker(x)).Take(12).Select(x => x.Length > 160 ? x[..160] : x);
        return $"Customer Services: mockup image verification failed after 3 attempts; manual review required.\n\nEmail: {customerEmail}\nLogo: {logo}\n\nQuote ID: {job.QuoteRecordId}\nJob ID: {job.Id}\n\nVerification failures:\n- {string.Join("\n- ", reasons)}";
    }
}
