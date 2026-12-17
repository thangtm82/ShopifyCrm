using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;
using ShopifyCrm.Services;

namespace ShopifyCrm.Controllers;

[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ZohoConversationsController(CrmDbContext db, IConfiguration config, ConversationOperations operations) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (!config.GetValue<bool>("QuotesUi:LocalDevelopmentOnly") || HttpContext.Connection.RemoteIpAddress is not { } ip || !System.Net.IPAddress.IsLoopback(ip)) return NotFound();
        var rows = await db.ZohoConversations.AsNoTracking().Include(x => x.Messages).ThenInclude(m => m.Analysis).Include(x => x.Revisions).OrderByDescending(x => x.UpdatedAt).Take(100).ToListAsync(ct);
        return Json(rows.Select(x => new { x.Id, x.ThreadId, x.State, x.UpdatedAt, messages = x.Messages.Count, revisions = x.Revisions.Count,
            details = x.Messages.OrderByDescending(m => m.ReceivedAt).Take(10).Select(m => new { m.Id, m.State, intent = m.Analysis?.Intent, confidence = m.Analysis?.Confidence, manualReview = m.Analysis?.NeedsHumanReview ?? false, attachments = m.Attachments.Select(a => new { a.FileName, a.ContentType, a.Size, a.Rejected }) }) }));
    }

    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> Approve(long id, CancellationToken ct) => Change(id, operations.ApproveAsync(id, ct));
    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> Reject(long id, CancellationToken ct) => Change(id, operations.RejectAsync(id, ct));
    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> Retry(long id, CancellationToken ct) => Change(id, operations.RetryAsync(id, ct));
    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> ReconcileUncertain(long id, CancellationToken ct) => Change(id, operations.ReconcileUncertainAsync(id, ct));
    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> RetryDelivery(long id, CancellationToken ct) => Change(id, operations.RetryDeliveryAsync(id, ct));
    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> ReconcileDelivery(long id, CancellationToken ct) => Change(id, operations.ReconcileDeliveryAsync(id, ct));

    private static async Task<IActionResult> Change(long id, Task<bool> transition) => await transition ? new OkObjectResult(new { id, changed = true }) : new NotFoundResult();
}
