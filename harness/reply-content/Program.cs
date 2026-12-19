using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ShopifyCrm.Services;

const string request = "Hãy tạo một phiên bản mới với ánh sáng neon mát dịu hơn";
const string oldImage = """<img src="/mail/ImageDisplay?f=old.png&amp;cid=old-cid">""";
const string newImage = """<img src="/mail/ImageDisplay?na=1&amp;nmsgId=42&amp;f=2.png&amp;cid=new-cid" alt="2.png">""";
var quoted = """<div class="x_123_gmail_quote_container x_123_gmail_quote"><div class="x_123_gmail_attr">On Monday someone wrote:</div>""" +
    "<blockquote><p>Make the sign 71 inches and red.</p>" + new string('q', 5_000) + oldImage +
    """<a href="https://example.invalid/old-product">Original mockup</a></blockquote></div>""";
var plainReply = $"<div dir=\"ltr\">{request}</div>{quoted}";
var imageReply = $"<div dir=\"ltr\">{request}{newImage}<br></div>{quoted}";

Check(plainReply.Length > 3_900, "fixture must exceed previous raw-body limit");
var latest = ReplyContentExtractor.ExtractLatestReply(imageReply);
Check(latest.IsVerified && latest.Text == request, "extract only latest Vietnamese reply");
Check(latest.InlineContentIds.SetEquals(["new-cid"]), "Zoho ImageDisplay CID from latest");
Check(latest.QuotedInlineContentIds.SetEquals(["old-cid"]), "CID from quoted email");
Check(!latest.HasUnresolvedImages && !latest.HasLinkReferences, "quoted product link excluded");
Check(latest.IsQuotedOnly("old-cid") && !latest.IsQuotedOnly("new-cid"), "quoted-only selection");

var cid = ReplyContentExtractor.ExtractLatestReply("""<p>Change &amp; brighten<img src='cid:NEW%40example'></p><blockquote><img src="cid:new%40example"></blockquote>""");
Check(cid.Text == "Change & brighten" && cid.InlineContentIds.Contains("new@example") && !cid.IsQuotedOnly("<new@example>"), "same CID in latest and quote remains a candidate");
Check(ReplyContentExtractor.ExtractLatestReply("Change the color.\r\nOn Monday John wrote:\r\n> Old reply").Text == "Change the color.", "plain text quote");
Check(!ReplyContentExtractor.ExtractLatestReply("Change it.\n> Old reply\nActually, cancel it.").IsVerified, "interleaved text is ambiguous");
Check(!ReplyContentExtractor.ExtractLatestReply("<p>Change it.</p><blockquote>Old reply</blockquote><p>Actually, cancel it.</p>").IsVerified, "interleaved HTML is ambiguous");
Check(ReplyContentExtractor.ExtractLatestReply("<blockquote>Change the color.</blockquote>").Text.Length == 0, "quote-only is not a request");
Check(ReplyContentExtractor.ExtractLatestReply("""<p>Change color<img src="https://example.invalid/reference.png"></p>""").HasUnresolvedImages, "unverified image must not be silently ignored");
Check(ReplyContentExtractor.ExtractLatestReply("""<p>Use <a href="https://example.invalid/reference">this artwork</a></p>""").HasLinkReferences, "linked artwork guard retained");

var old = new InventoryItem("11", "old-cid", "old.png", "image/png");
var fresh = new InventoryItem("12", "new-cid", "2.png", "image/png");
var unknown = new InventoryItem("13", "unknown-cid", "unknown.png", "image/png");
var attachment = new InventoryItem("14", null, "customer.png", "image/png");
var pdf = new InventoryItem("15", null, "customer.pdf", "application/pdf");

var (ignored, ignoredPaths) = await ReadImages(plainReply, [old], []);
Check(ignored.FailureCode is null && ignored.Images.Count == 0 && !ignored.HasArtworkCandidates, "quoted-only provider inventory must not block a text-only change");
Check(ignoredPaths.Count == 1, "quoted attachment is never downloaded");

var (mixed, mixedPaths) = await ReadImages(imageReply, [fresh, old], []);
Check(mixed.FailureCode is null && mixed.HasArtworkCandidates && mixed.Images.Count == 1 && mixed.Images[0].ContentId == "new-cid", "download only new inline image");
Check(mixedPaths.Count == 2 && mixedPaths.All(path => !path.Contains("old-cid")), "old CID not requested");

var (shared, _) = await ReadImages($"<p>Change color{oldImage}</p>{quoted}", [old], []);
Check(shared.FailureCode is null && shared.Images.Count == 1 && shared.HasArtworkCandidates, "shared CID must not be ignored");

var (withAttachment, _) = await ReadImages(plainReply, [old], [attachment]);
Check(withAttachment.FailureCode is null && withAttachment.Images.Single().Id == "14" && withAttachment.HasArtworkCandidates, "direct attachment remains a candidate");
var (withUnknown, _) = await ReadImages(plainReply, [old, unknown], []);
Check(withUnknown.FailureCode is null && withUnknown.Images.Single().ContentId == "unknown-cid" && withUnknown.HasArtworkCandidates, "unclassified inline metadata remains a candidate");
var (unsupported, _) = await ReadImages(plainReply, [old], [pdf]);
Check(unsupported.FailureCode is null && unsupported.Images.Count == 0 && unsupported.HasArtworkCandidates, "unsupported attachment still requires review");

var (missing, _) = await ReadImages(imageReply, [old], []);
Check(missing.FailureCode == "incomplete_inventory", "missing current CID must not be treated as empty inventory");
var (empty, emptyPaths) = await ReadImages(plainReply, [], []);
Check(empty.FailureCode is null && !empty.HasArtworkCandidates && emptyPaths.Any(path => path.EndsWith("/details")), "empty inventory still requires affirmative provider proof");
var (remote, _) = await ReadImages("""<p>Change color<img src="https://example.invalid/sample.png"></p>""", [], []);
Check(remote.FailureCode is null && remote.HasArtworkCandidates, "unverified remote image requires review without fetching external URL");

Console.WriteLine("ReplyContent checks passed.");

static void Check(bool value, string label)
{
    if (!value) throw new InvalidOperationException("FAIL: " + label);
    Console.WriteLine("PASS: " + label);
}

static async Task<(ZohoReplyImagesResult Result, List<string> Paths)> ReadImages(string body, InventoryItem[] inlineItems, InventoryItem[] attachments)
{
    using var handler = new FakeZohoHandler(inlineItems, attachments);
    using var http = new HttpClient(handler);
    var options = new ZohoMailOptions { AccountId = "1", FolderId = "2", AccessToken = "test-only" };
    var oauth = new ZohoOAuthClient(http, new ZohoOAuthOptions(), NullLogger<ZohoOAuthClient>.Instance);
    var client = new ZohoHttpClient(http, options, new ZohoAccessTokenProvider(oauth, options), NullLogger<ZohoHttpClient>.Instance);
    var result = await client.GetVerifiedReplyImagesAsync("1", "2", "42", body, CancellationToken.None);
    return (result, handler.Paths);
}

sealed record InventoryItem(string attachmentId, string? cid, string attachmentName, string contentType);

sealed class FakeZohoHandler(InventoryItem[] inlineItems, InventoryItem[] attachments) : HttpMessageHandler
{
    public List<string> Paths { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("Missing request URI");
        if (uri.Host != "mail.zoho.com" || !uri.AbsolutePath.StartsWith("/api/accounts/1/folders/2/messages/42/"))
            throw new InvalidOperationException("Unexpected provider URI: " + uri);
        Paths.Add(uri.PathAndQuery);
        if (uri.AbsolutePath.EndsWith("/attachmentinfo"))
            return Task.FromResult(Json(new { status = new { code = 200 }, data = new {
                accountId = "1", folderId = "2", messageId = "42", attachments, inline = inlineItems,
                hasAttachment = attachments.Length > 0, hasInline = inlineItems.Length > 0
            } }));
        if (uri.AbsolutePath.EndsWith("/details"))
            return Task.FromResult(Json(new { status = new { code = 200 }, data = new {
                accountId = "1", folderId = "2", messageId = "42", hasAttachment = false, hasInline = false
            } }));
        if (uri.AbsolutePath.EndsWith("/inline") || uri.AbsolutePath.Contains("/attachments/"))
        {
            // Valid one-pixel PNG; no real Zoho, AI, DB or image generator called.
            var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jU7sAAAAASUVORK5CYII=");
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return Task.FromResult(response);
        }
        throw new InvalidOperationException("Unexpected endpoint: " + uri);
    }

    private static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json")
    };
}
