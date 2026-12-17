using Microsoft.AspNetCore.Mvc;
using ShopifyCrm.Services;

namespace ShopifyCrm.Controllers;

[ApiController, Route("diagnostics/zoho-reply")]
public sealed class ZohoReplyDiagnosticsController(
    ZohoReplyReadbackService readback, IConfiguration configuration) : ControllerBase
{
    [HttpGet("readback")]
    public async Task<IActionResult> Readback(CancellationToken ct)
    {
        if (!configuration.GetValue<bool>("Diagnostics:ZohoReplyReadbackEnabled") ||
            HttpContext.Connection.RemoteIpAddress is not { } ip || !System.Net.IPAddress.IsLoopback(ip))
            return NotFound();
        return Ok(await readback.ReadAsync(ct));
    }
}