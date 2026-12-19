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

Check(ReplyMockupPolicy.SelectReferenceImages(ReplyContentExtractor.ExtractLatestReply(plainReply), withUnknown.Images).Length == 0,
    "unclassified inline inventory is not a current visual reference");
Check(ReplyMockupPolicy.SelectReferenceImages(latest, mixed.Images).Single().ContentId == "new-cid",
    "verified current inline image is a visual reference");
Check(ReplyMockupPolicy.SelectReferenceImages(ReplyContentExtractor.ExtractLatestReply(plainReply), withAttachment.Images).Single().Id == "14",
    "verified direct attachment is a visual reference");

// Business rules: only the customer's text determines intent.
// AI-provided paths/IDs and the presence of reference images are deliberately irrelevant.
AiDecision Change(string intent, string text, string refs = "[]") => new(intent, .98m, text, text, refs, false, "test");
var colorDecision = Change("COLOR_CHANGE", request, """["https://example.invalid/untrusted-ai-path"]""");
Check(ReplyMessageAnalysis.Classify(request, colorDecision, "custom").Changes is not null, "lighting request creates mockup regardless of AI reference data");
Check(ReplyMessageAnalysis.Classify(request, colorDecision with { ImageReferences = "[]" }, "custom").Changes is not null, "lighting request does not require any reference IDs");
const string newVersion = "Please make a new mockup with a new design.";
Check(ReplyMessageAnalysis.Classify(newVersion, Change("DESIGN_CHANGE", newVersion), "custom").Changes is not null, "new design wording is not replacement");
const string font = "Hãy thay đổi font chữ logo.";
Check(ReplyMessageAnalysis.Classify(font, Change("DESIGN_CHANGE", font), "text").Changes is not null, "text logo font change");
Check(ReplyMessageAnalysis.Classify(font, Change("DESIGN_CHANGE", font), "custom").Reason == "reply_font_requires_text_logo", "custom logo font change requires review");
Check(ReplyMessageAnalysis.Classify(font, Change("DESIGN_CHANGE", font), null).Review, "unknown original logo type requires review");
const string fontSize = "Change font to a smaller cursive typeface.";
Check(ReplyMessageAnalysis.Classify(fontSize, Change("DESIGN_CHANGE", fontSize), "text").Changes is not null, "font size wording is not a sign width change");
const string softGlow = "Please make the glow smaller and softer.";
Check(ReplyMessageAnalysis.Classify(softGlow, Change("COLOR_CHANGE", softGlow), "custom").Changes is not null, "smaller glow is not a size change");
const string replace = "Replace the existing logo with the attached logo.";
Check(ReplyMessageAnalysis.Classify(replace, Change("LOGO_CHANGE", replace), "text").Reason == "replacement_artwork_review", "explicit logo replacement remains manual");
Check(ReplyMessageAnalysis.Classify("How much does it cost?", Change("PRICE_INQUIRY", "How much does it cost?"), "text").Changes is null, "attachment does not turn price inquiry into revision");
Check(ReplyMessageAnalysis.Classify("See attachment", Change("UNCLEAR", "See attachment"), "text").Changes is null, "attachment alone cannot create");
const string matchRef = "Change the color like the attached image.";
Check(ReplyMessageAnalysis.Classify(matchRef, Change("COLOR_CHANGE", matchRef), "custom").Changes is not null, "explicit reference-driven color change is actionable from text alone");
const string size = "Change the size to 25 in.";
Check(ReplyMessageAnalysis.Classify(size, Change("SIZE_CHANGE", size), "text").Width == 25, "text catalog size");
Check(ReplyMessageAnalysis.Classify(size, Change("SIZE_CHANGE", size), "custom").Review, "invalid custom catalog size");
Check(ReplyMessageAnalysis.Classify(request, colorDecision with { Confidence = .8m }, "text").Review, "confidence guard remains");

var pinnedReferences = new[] { new ReplyReferenceImage(17, new string('a', 64)), new ReplyReferenceImage(18, new string('b', 64)) };
Check(ReplyMockupPolicy.ValidReferences(pinnedReferences), "validated reference IDs and hashes are handoff metadata");
Check(!ReplyMockupPolicy.ValidReferences([pinnedReferences[0], pinnedReferences[0]]), "duplicate reference IDs rejected");
Check(ReplyMockupPolicy.OriginalLogoType("""{"plan":{"logoType":"text"}}""") == "text", "read stored original logo type");
Check(ReplyMockupPolicy.OriginalSelectedSize("""{"plan":{"logoType":"text","size":25}}""", "text") == 25, "preserve original text-logo size");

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
