using Microsoft.AspNetCore.Mvc;
using ShopifyCrm.Models;
using ShopifyCrm.Services;

namespace ShopifyCrm.Controllers;

public sealed class ZohoMailController(ZohoMailSender sender, IConfiguration config, ZohoMailOptions options) : Controller
{
    [HttpGet]
    public IActionResult TestSend()
    {
        if (!config.GetValue<bool>("QuotesUi:LocalDevelopmentOnly") || HttpContext.Connection.RemoteIpAddress is not { } ip || !System.Net.IPAddress.IsLoopback(ip))
            return NotFound();
        return View(new ZohoMailTestInput { BodyTemplate = LoadTemplate() });
    }

    private string LoadTemplate()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, options.TemplatePath));
        var templates = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Templates"));
        return path.StartsWith(templates + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(path)
            ? System.IO.File.ReadAllText(path) : "";
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> TestSend(ZohoMailTestInput input, CancellationToken ct)
    {
        if (!config.GetValue<bool>("QuotesUi:LocalDevelopmentOnly") || HttpContext.Connection.RemoteIpAddress is not { } ip || !System.Net.IPAddress.IsLoopback(ip))
            return NotFound();
        if (!ModelState.IsValid) return View(input);
        var result = await sender.SendTestAsync(input.RecipientEmail, input.ProductName, input.ProductUrl, input.ProductImageUrl, input.SubjectTemplate, input.BodyTemplate, ct);
        ViewBag.Result = result.Success ? "Test email sent." : $"Send failed: {result.FailureCode ?? "unknown"}";
        return View(new ZohoMailTestInput { SubjectTemplate = input.SubjectTemplate, BodyTemplate = input.BodyTemplate });
    }
}
