using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;
using ShopifyCrm.Services;
using System.ComponentModel.DataAnnotations;
using System.Net;

namespace ShopifyCrm.Controllers;
// Existing app has no authentication. Explicit opt-in + direct loopback peer only, in any environment.
// A loopback proxy can expose this UI to remote users: do not use behind a shared reverse proxy.
// Add real authentication/authorization before shared use; forwarded headers are not trusted here.
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class QuotesController(CrmDbContext db, IConfiguration config, IQuoteMockupProcessor processor) : Controller
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        var ip = HttpContext.Connection.RemoteIpAddress;
        if (!config.GetValue<bool>("QuotesUi:LocalDevelopmentOnly") || ip == null || !IPAddress.IsLoopback(ip))
            context.Result = NotFound();
        base.OnActionExecuting(context);
    }
    [HttpGet]
    public async Task<IActionResult> Index(int page = 1, QuoteStatus? status = null, CancellationToken ct = default)
    {
        if (!ValidNavigation(page, status)) return BadRequest(ModelState);
        var query = db.Quotes.AsNoTracking();
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        var total = await query.LongCountAsync(ct);
        var pages = Math.Max(1L, total / 50 + (total % 50 == 0 ? 0 : 1));
        if (page > pages) return RedirectToAction(nameof(Index), new { page = Math.Min(pages, 100000), status });
        ViewBag.Page = page;
        ViewBag.Status = status;
        ViewBag.Total = total;
        ViewBag.Pages = pages;
        return View(await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Skip((page - 1) * 50).Take(50).Include(x => x.Responses).Include(x => x.Files).Include(x => x.Mockup).AsSplitQuery().ToListAsync(ct));
    }
    bool ValidNavigation(int page, QuoteStatus? status)
        => ModelState.IsValid && page >= 1 && page <= 100000 && (!status.HasValue || Enum.IsDefined(status.Value));
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateMockup(long id, CancellationToken ct, int page = 1, QuoteStatus? filterStatus = null)
    {
        if (id <= 0 || !ValidNavigation(page, filterStatus)) return BadRequest(ModelState);
        string? message;
        bool runNow = false;
        // Dispose preparation transaction before any paid provider call.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var quote = await db.Quotes.FromSqlInterpolated($"SELECT * FROM \"Quotes\" WHERE \"Id\" = {id} FOR UPDATE").SingleOrDefaultAsync(ct);
            if (quote == null) return NotFound();
            await db.Entry(quote).Reference(x => x.Mockup).LoadAsync(ct);
            await db.Entry(quote).Collection(x => x.Files).LoadAsync(ct);
            var retrySource = MockupPolicy.CanRetrySourceSelection(quote);
            // Quote row lock serializes manual clicks; revision token also guards job updates.
            if (retrySource && await db.MockupArtifacts.AnyAsync(x => x.QuoteMockupId == quote.Mockup!.Id, ct))
                retrySource = false;
            message = retrySource ? null : MockupPolicy.ManualBlockReason(quote);
            if (!retrySource && quote.Mockup?.State == "NeedsReview")
                message = "Đã có tác vụ cần đối chiếu thủ công; không gọi lại để tránh tính phí trùng.";
            if (message == null)
            {
                var job = quote.Mockup;
                if (retrySource)
                {
                    await db.Entry(quote).Collection(x => x.Responses).LoadAsync(ct);
                    var recovered = MockupPolicy.Enqueue(quote)!;
                    job!.Document = recovered.Document;
                    job.State = "Pending";
                    job.Revision++;
                    job.UpdatedAt = DateTime.UtcNow;
                }
                if (job == null)
                {
                    await db.Entry(quote).Collection(x => x.Files).LoadAsync(ct);
                    await db.Entry(quote).Collection(x => x.Responses).LoadAsync(ct);
                    job = MockupPolicy.EnqueueManual(quote);
                    if (job != null) db.QuoteMockups.Add(job);
                }
                if (job != null && MockupPolicy.CanContinueProduct(job, quote.IsReplyRequote))
                {
                    var doc = System.Text.Json.JsonSerializer.Deserialize<MockupDocument>(job.Document, MockupPolicy.Json)!;
                    var artifacts = await db.MockupArtifacts.AsNoTracking().Where(x => x.QuoteMockupId == job.Id).ToListAsync(ct);
                    if (!(quote.IsReplyRequote ? MockupPolicy.ReplyContinuationArtifactsReady(doc, artifacts)
                        : MockupPolicy.ArtifactsReady(doc, artifacts)))
                    {
                        // Leave document, known product identity and history untouched; never call providers.
                        TempData["MockupMessage"] = "Chưa hoàn tất mockup; xem trạng thái đã lưu và đối chiếu thủ công trước khi thử lại.";
                        return RedirectToAction(nameof(Index), new { page, status = filterStatus });
                    }
                    if (quote.IsReplyRequote)
                    {
                        // Explicit, one-job continuation. Ready is claimed by the same processor
                        // which validates the stored copy and skips rendering an already complete pair.
                        job.State = "Ready";
                    }
                    else
                    {
                        MockupPolicy.QueueProduct(doc, artifacts);
                        job.Document = System.Text.Json.JsonSerializer.Serialize(doc, MockupPolicy.Json);
                        job.State = "ProductPending";
                    }
                    job.Revision++;
                    job.UpdatedAt = DateTime.UtcNow;
                }
                runNow = job?.State is "Pending" or "Ready" or "VerifyPending" or "ProductPending" or "ProductPublishPending";
                message = runNow ? "Đang tạo mockup ngay; có thể phát sinh phí AI."
                    : job == null ? "Không có ảnh nguồn; đã tiếp nhận xử lý, chưa gọi AI."
                    : "NeedsReview: cần đối chiếu ảnh nguồn thủ công; chưa gọi AI.";
                QuoteWorkflow.Change(quote, runNow ? QuoteStatus.CreatingMockup : job == null ? QuoteStatus.Accepted : quote.Status,
                    message, "Local development operator");
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        if (runNow)
        {
            try
            {
                var state = await processor.RunManualAsync(id, ct);
                message = state switch
                {
                    "Completed" or "ProductCreated" => "Đã tạo Shopify product ACTIVE và xác nhận xuất bản Online Store; không gửi email.",
                    "NeedsReview" or "Clarification" => "Cần xem chi tiết để làm rõ hoặc đối chiếu thủ công; chưa hoàn tất mockup.",
                    _ => "Tác vụ đang bận hoặc cần đối chiếu; xem trạng thái đã lưu. Không tự gửi lại để tránh tính phí trùng."
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                HttpContext.RequestServices.GetRequiredService<ILogger<QuotesController>>()
                    .LogError(ex, "Manual mockup processing failed for quote {QuoteId}, step {Step} ({ErrorType}).", id, "run-manual", ex.GetType().Name);
                // Never expose provider payloads/PII or reset uncertain committed in-flight state.
                message = "Chưa hoàn tất mockup; xem trạng thái đã lưu và đối chiếu thủ công trước khi thử lại.";
            }
        }
        TempData["MockupMessage"] = message;
        return RedirectToAction(nameof(Index), new { page, status = filterStatus });
    }
    [HttpGet]
    public async Task<IActionResult> Details(long id, CancellationToken ct, int page = 1, QuoteStatus? filterStatus = null, string? telemetryStage = null, string? telemetryOutcome = null)
    {
        if (!ValidNavigation(page, filterStatus)) return BadRequest(ModelState);
        ViewBag.Page = page;
        ViewBag.FilterStatus = filterStatus;
        ViewBag.TelemetryStage = telemetryStage;
        ViewBag.TelemetryOutcome = telemetryOutcome;
        var quote = await db.Quotes.AsNoTracking().Include(x => x.Responses).Include(x => x.Files).Include(x => x.History).Include(x => x.Mockup).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (quote == null) return NotFound();
        ViewBag.ProductionFlowTelemetry = ProductionFlowTelemetryPanel.Readback(quote, telemetryStage, telemetryOutcome);
        return View(quote);
    }
    // Same opt-in, direct-loopback access gate as every Quotes action. Never expose
    // a general image-ID endpoint or return customer-supplied HTML/SVG.
    [HttpGet]
    public async Task<IActionResult> ReplyImage(long id, long fileId, CancellationToken ct)
    {
        if (id <= 0 || fileId <= 0) return NotFound();
        var quote = await db.Quotes.AsNoTracking().Include(q => q.Files).SingleOrDefaultAsync(q => q.Id == id, ct);
        var file = quote?.Files.SingleOrDefault(f => f.Id == fileId);
        if (quote == null || !ReplyDbImage.IsMappedQuote(quote) || file == null || !ReplyDbImage.Eligible(file))
            return NotFound();
        try
        {
            var image = await QuoteImageSourceResolver.ReadReplyAsync(db, id, file.Url!, displayOnly: true, ct: ct);
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(image.Bytes, image.ContentType);
        }
        catch (MockupDiagnosticException) { return NotFound(); }
    }

    [HttpGet]
    public async Task<IActionResult> MockupImage(long id, string key, CancellationToken ct)
    {
        if (!Guid.TryParseExact(key, "N", out _)) return NotFound();
        var artifact = await db.MockupArtifacts.AsNoTracking()
            .Where(x => x.Key == key && db.QuoteMockups.Any(m => m.Id == x.QuoteMockupId && m.QuoteRecordId == id))
            .Select(x => x.Png).SingleOrDefaultAsync(ct);
        return artifact == null ? NotFound() : File(artifact, "image/png", $"mockup-{key}.png");
    }
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeStatus(long id, StatusInput input, CancellationToken ct, int page = 1, QuoteStatus? filterStatus = null)
    {
        if (!ValidNavigation(page, filterStatus)) return BadRequest(ModelState);
        if (!input.Status.HasValue || !Enum.IsDefined(input.Status.Value) || !ModelState.IsValid) return BadRequest(ModelState);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Lock quote to serialize concurrent local status edits, including history old/new values.
        var quote = await db.Quotes.FromSqlInterpolated($"SELECT * FROM \"Quotes\" WHERE \"Id\" = {id} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (quote == null) return NotFound();
        if (input.Status == QuoteStatus.ProductCreated)
        {
            await db.Entry(quote).Reference(x => x.Mockup).LoadAsync(ct);
            var doc = quote.Mockup == null ? null : System.Text.Json.JsonSerializer.Deserialize<MockupDocument>(quote.Mockup.Document, MockupPolicy.Json);
            if (doc?.Product is not { State: "created", CollectionsConfirmed: true, Confirmed: { Status: "ACTIVE" } confirmed, Publication: { } publication } || !ShopifyGraphQL.ValidProductId(confirmed.Id) || !new ShopifyGraphQL.PublicationResult(publication, []).IsSuccess)
                return BadRequest("Confirmed ACTIVE product, all three collections and Online Store publication required.");
        }
        if (quote.Status != input.Status)
        {
            quote.History.Add(new() { OldStatus = quote.Status, NewStatus = input.Status.Value, ChangedAt = DateTime.UtcNow, Actor = "Local development operator", Notes = input.Notes });
            quote.Status = input.Status.Value;
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return RedirectToAction(nameof(Details), new { id, page, filterStatus });
    }
}
public class StatusInput
{
    [Required] public QuoteStatus? Status { get; set; }
    [StringLength(2000)] public string? Notes { get; set; }
}

