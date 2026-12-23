using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;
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
var (genericAttachment, _) = await ReadImages(plainReply, [], [attachment], "application/octet-stream");
Check(genericAttachment.FailureCode is null && genericAttachment.Images.Single().ContentType == "image/png",
    "verified Zoho octet-stream PNG gets its true raster MIME");
var (conflictingAttachment, _) = await ReadImages(plainReply, [], [attachment], "image/jpeg");
Check(conflictingAttachment.FailureCode is null && conflictingAttachment.Images.Single().ContentType == "image/jpeg",
    "specific conflicting MIME is not silently overwritten");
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
Check(ReplyMessageAnalysis.Classify(request, colorDecision).Changes is not null, "lighting request creates mockup regardless of AI reference data");
Check(ReplyMessageAnalysis.Classify(request, colorDecision with { ImageReferences = "[]" }).Changes is not null, "lighting request does not require any reference IDs");
const string newVersion = "Please make a new mockup with a new design.";
Check(ReplyMessageAnalysis.Classify(newVersion, Change("DESIGN_CHANGE", newVersion)).Changes is not null, "new design wording is not replacement");
const string font = "Hãy thay đổi font chữ logo.";
var fontResult = ReplyMessageAnalysis.Classify(font, Change("DESIGN_CHANGE", font));
Check(fontResult.Changes is not null && fontResult.RequiresTextLogo, "font request is actionable without original quote; logo type is a downstream constraint");
Check(ReplyMessageAnalysis.Classify(font, Change("DESIGN_CHANGE", font) with { NeedsHumanReview = true }).Review, "explicit AI review requirement remains");
const string fontSize = "Change font to a smaller cursive typeface.";
Check(ReplyMessageAnalysis.Classify(fontSize, Change("DESIGN_CHANGE", fontSize)).Changes is not null, "font size wording is not a sign width change");
const string softGlow = "Please make the glow smaller and softer.";
Check(ReplyMessageAnalysis.Classify(softGlow, Change("COLOR_CHANGE", softGlow)).Changes is not null, "smaller glow is not a size change");
const string replace = "Replace the existing logo with the attached logo.";
Check(ReplyMessageAnalysis.Classify(replace, Change("LOGO_CHANGE", replace)).Reason == "replacement_artwork_review", "explicit logo replacement remains manual");
Check(ReplyMessageAnalysis.Classify("How much does it cost?", Change("PRICE_INQUIRY", "How much does it cost?")).Changes is null, "attachment does not turn price inquiry into revision");
Check(ReplyMessageAnalysis.Classify("See attachment", Change("UNCLEAR", "See attachment")).Changes is null, "attachment alone cannot create");
const string matchRef = "Change the color like the attached image.";
Check(ReplyMessageAnalysis.Classify(matchRef, Change("COLOR_CHANGE", matchRef)).Changes is not null, "explicit reference-driven color change is actionable from text alone");
const string size = "Change the size to 25 in.";
Check(ReplyMessageAnalysis.Classify(size, Change("SIZE_CHANGE", size)).Width == 25, "accept width offered by either catalog before logo type is known");
const string badSize = "Change the size to 999 in.";
Check(ReplyMessageAnalysis.Classify(badSize, Change("SIZE_CHANGE", badSize)).Review, "unsupported width requires review");
Check(ReplyMessageAnalysis.Classify(request, colorDecision with { Confidence = .8m }).Review, "confidence guard remains");
const string video = "Can you create a promotional video for me?";
Check(ReplyMessageAnalysis.Classify(video, Change("VIDEO_REQUEST", video)) is { Changes: null, Review: false, Reason: "video_request" }, "video-only intent does not create neon mockup");
Check(IntentDecisionEngine.DecideReply("DESIGN_CHANGE").CreateMockup, "reply decision has no quote prerequisite");
Check(!IntentDecisionEngine.Decide("DESIGN_CHANGE", false).CreateMockup, "legacy quote-dependent decision unchanged");

var pinnedReferences = new[] { new ReplyReferenceImage(17, new string('a', 64)), new ReplyReferenceImage(18, new string('b', 64)) };
Check(ReplyMockupPolicy.ValidReferences(pinnedReferences), "validated reference IDs and hashes are handoff metadata");
Check(!ReplyMockupPolicy.ValidReferences([pinnedReferences[0], pinnedReferences[0]]), "duplicate reference IDs rejected");

// Exercise the production AcceptAsync -> AnalyzeAsync -> FinishAsync path with a standalone
// marketing-email reply. A mock AI returns fixed decisions; no external calls or renderer run.
var factory = new ReplyTestDbFactory();
var ct = CancellationToken.None;
var mailOptions = new ZohoMailOptions { AccountId = "1", FolderId = "2" };
var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jU7sAAAAASUVORK5CYII=");
var reference = new ZohoReplyImagePayload("attachment", "test-logo", null, "logo.png", "image/png", png);
var inbound = new ZohoInboundEnvelope("1001", null, null, null, "search summary must not be analyzed", [],
    Subject: "Re: Marketing campaign", Sender: "Jane Doe <customer@example.invalid>", ProviderReceivedAt: DateTime.UtcNow.AddMinutes(-1), FolderId: "2");
var fakeAi = new ReplyTestAi(colorDecision, request);
var service = new ReplyMessageAnalysis(factory, new ReplyTestMail(plainReply, [reference]), mailOptions, fakeAi);
var accepted = await service.AcceptAsync(inbound, ct) ?? throw new InvalidOperationException("Standalone reply was not accepted");
Check(accepted.Inserted && accepted.Pending, "accept reply with no QuoteRecordId");
Check(await service.AnalyzeAsync(accepted.Id, ct), "complete standalone mockup request");
Check(fakeAi.Calls == 1, "AI called for standalone reply");
await using (var db = factory.CreateDbContext())
{
    var message = await db.ZohoConversationMessages.Include(x => x.Conversation).SingleAsync(x => x.Id == accepted.Id);
    Check(message.Conversation.QuoteRecordId is null && message.State == InboundMessageState.ReplyAnalysisCompleted, "conversation remains independent of any quote");
    var analysis = await db.AiAnalyses.SingleAsync(x => x.MessageId == accepted.Id);
    Check(analysis.Intent == "CREATE_MOCKUP" && analysis.AnalyzedContent == request && !analysis.NeedsHumanReview, "persist positive text-only decision");
    var quote = await db.Quotes.Include(x => x.Files).Include(x => x.Responses).SingleAsync();
    Check(quote.IsReplyRequote && quote.RequoteIdempotencyKey == QuoteRecord.ReplyRequoteKeyPrefix + accepted.Id &&
        quote.Status == QuoteStatus.NewlySynced, "create one new quote keyed by the reply");
    Check(quote.Type == "re_design" && quote.ExternalId == 0 && quote.Object == "requote" &&
        quote.FormId == 0 && quote.CustomiserId == 0 && quote.SubmissionNumber == 0, "local quote identity and type");
    Check(quote.Files.Count == 1 && quote.Responses.Count == 7, "one image and all seven form responses");
    using var payload = JsonDocument.Parse(quote.RawPayload);
    var root = payload.RootElement;
    Check(root.EnumerateObject().Select(p => p.Name).SequenceEqual(new[] { "id", "type", "files", "design", "object", "form_id",
        "responses", "created_at", "utm_params", "ad_click_ids", "customiser_id", "submission_number" }), "exact original twelve-field payload schema");
    Check(root.GetProperty("id").GetInt32() == 0 && root.GetProperty("type").GetString() == "re_design" &&
        root.GetProperty("design").ValueKind == JsonValueKind.Null && root.GetProperty("object").GetString() == "requote" &&
        root.GetProperty("form_id").GetInt32() == 0 && root.GetProperty("customiser_id").GetInt32() == 0 &&
        root.GetProperty("submission_number").GetInt32() == 0 && root.GetProperty("utm_params").EnumerateObject().Count() == 0 &&
        root.GetProperty("ad_click_ids").EnumerateObject().Count() == 0 && root.GetProperty("created_at").GetDateTime() == quote.CreatedAt,
        "raw payload identity, default objects and UTC timestamp match record");
    var values = new[] { "Jane", "Doe", "customer@example.invalid", "", "20 in (from $200 – $300)", "", request };
    var labels = new[] { "First Name", "Last Name", "Email", "Phone", "Preferred size & price range", "Budget (optional)", "Tell us about your sign" };
    var fieldIds = new[] { "01b43f95-4517-4198-96fe-358ca8114e0d", "67588ceb-47b0-4063-9f81-7fd553ede413", "026d0692-aed9-4388-9183-60d631ecd3df",
        "7ae00c6a-5b97-4b20-ba9b-900567ad3e86", "3e64a45a-3ff6-42d7-b10a-be44213329e6", "e584d654-98d8-4626-bfed-a20620f095a4", "46a68a1c-4f6e-433e-a4cc-a09dc442fa9e" };
    var inputTypes = new[] { "text", "text", "email", "tel", "select", "select", "textarea" };
    var rawResponses = root.GetProperty("responses");
    for (var i = 0; i < labels.Length; i++)
    {
        var row = quote.Responses.Single(r => r.Position == i);
        var raw = rawResponses[i];
        Check(raw.GetProperty("label").GetString() == labels[i] && raw.GetProperty("value").GetString() == values[i] &&
            raw.GetProperty("field_id").GetString() == fieldIds[i] && raw.GetProperty("input_type").GetString() == inputTypes[i] &&
            row.Label == labels[i] && JsonSerializer.Deserialize<string>(row.Value) == values[i] &&
            row.FieldId == fieldIds[i] && row.InputType == inputTypes[i], "response mapping " + labels[i]);
    }
    var stored = await db.ZohoReplyImages.SingleAsync(i => i.MessageId == accepted.Id);
    var file = quote.Files.Single();
    var rawFile = root.GetProperty("files")[0];
    Check(rawFile.EnumerateObject().Count() == 5 && rawFile.GetProperty("url").GetString() == file.Url &&
        rawFile.GetProperty("kind").GetString() == "customer_upload" && rawFile.GetProperty("field_id").GetString() == ReplyQuoteMapper.AttachmentFieldId &&
        rawFile.GetProperty("file_index").GetInt32() == 0 && rawFile.GetProperty("original_filename").GetString() == "logo.png" &&
        file.FieldId == ReplyQuoteMapper.AttachmentFieldId && file.FileIndex == 0 && file.OriginalFilename == "logo.png",
        "file payload and QuoteFile match");
    Check(ReplyDbImage.TryParse(file.Url, out var locator) && locator?.Id == stored.Id && locator.Sha256 == stored.Sha256 &&
        stored.Content.SequenceEqual(png), "pin verified image by DB ID/hash");
    Check(MockupPolicy.CanAutoEnqueue(quote, DateTime.UtcNow), "standalone reply with verified file can enqueue");
    var job = MockupPolicy.Enqueue(quote)!;
    var doc = JsonSerializer.Deserialize<MockupDocument>(job.Document, MockupPolicy.Json)!;
    Check(job.State == "Pending" && doc.SourceUrl == file.Url && doc.Notes.Contains("[CNS-REQUESTEDSIZE] 20") &&
        doc.Notes.Contains(request), "normal enqueue consumes default size and reply notes");
    Check((await QuoteImageSourceResolver.ReadAsync(db, quote.Id, file.Url!, new RejectPublicSource(), ct)).SequenceEqual(png),
        "DB reader loads exact original bytes without public HTTP");
    Check(!MockupPolicy.SafeUrl(file.Url) && !MockupPolicy.Eligible(file), "public URL policy still rejects DB locators");
    // Reproduce Quote 100: legacy stored generic ContentType, intact PNG and matching hashes.
    stored.ContentType = "application/octet-stream";
    await db.SaveChangesAsync();
    var normalized = await QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, file.Url!, false, ct);
    Check(normalized.ContentType == "image/png" && normalized.Bytes.SequenceEqual(png),
        "legacy generic MIME PNG is accepted without rewriting stored data");
    Check(await QuoteImageSourceResolver.HasRecoverableGenericMimeSourceAsync(db, quote, ct),
        "verified generic source is suitable for legacy pre-provider recovery");
    stored.ContentType = "image/jpeg";
    await db.SaveChangesAsync();
    await RejectRuleAsync(() => QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, file.Url!, false, ct),
        "reply_image_format_mismatch", "concrete MIME conflicting with verified PNG fails");
    stored.ContentType = "text/html";
    await db.SaveChangesAsync();
    await RejectRuleAsync(() => QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, file.Url!, false, ct),
        "reply_image_invalid_mime", "specific non-image MIME cannot be normalized");
    stored.ContentType = "application/octet-stream";
    stored.Size++;
    await db.SaveChangesAsync();
    await RejectRuleAsync(() => QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, file.Url!, false, ct),
        "reply_image_size_mismatch", "generic MIME does not bypass size checks");
    stored.Size--;
    var changed = (byte[])png.Clone();
    changed[^1] ^= 1;
    stored.Content = changed;
    await db.SaveChangesAsync();
    await RejectRuleAsync(() => QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, file.Url!, false, ct),
        "reply_image_hash_mismatch", "generic MIME does not bypass binary hash checks");
    Check(!await QuoteImageSourceResolver.HasRecoverableGenericMimeSourceAsync(db, quote, ct),
        "corrupt generic source cannot trigger recovery");
    stored.Content = png;
    stored.ContentType = "image/png";
    await db.SaveChangesAsync();
    await RejectAsync(() => QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, file.Url!.Replace(stored.Sha256, new string('a', 64)), false, ct),
        "modified locator refused by quote membership");
    stored.Content = [0, 1, 2, 3];
    await db.SaveChangesAsync();
    await RejectAsync(() => QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, file.Url!, false, ct), "corrupt or changed bytes refused");
    stored.Content = png;
    await db.SaveChangesAsync();
    try
    {
        QuoteMapping.Parse(Newtonsoft.Json.Linq.JObject.Parse(quote.RawPayload), DateTime.UtcNow);
        throw new Exception("Vendor parser accepted local id zero");
    }
    catch (InvalidDataException) { }

}
var duplicate = await service.AcceptAsync(inbound, ct);
Check(duplicate is { Inserted: false, Pending: false } && duplicate.Id == accepted.Id, "duplicate poll recognizes completed reply");
Check(await service.AnalyzeAsync(accepted.Id, ct) && fakeAi.Calls == 1, "completed reply is not reanalyzed");
await using (var db = factory.CreateDbContext())
    Check(await db.Quotes.CountAsync() == 1 && await db.AiAnalyses.CountAsync() == 1, "duplicate poll cannot create another quote");

// No attachments and no source quote still permit a new mockup request from text.
var noImageService = new ReplyMessageAnalysis(factory, new ReplyTestMail(newVersion, []), mailOptions, new ReplyTestAi(Change("DESIGN_CHANGE", newVersion), newVersion));
var noImage = await noImageService.AcceptAsync(inbound with { MessageId = "1002" }, ct) ?? throw new InvalidOperationException();
Check(await noImageService.AnalyzeAsync(noImage.Id, ct), "new mockup text without artwork completes");
await using (var db = factory.CreateDbContext())
{
    Check(await db.Quotes.CountAsync() == 2 && await db.AiAnalyses.AnyAsync(x => x.MessageId == noImage.Id && x.Intent == "CREATE_MOCKUP"), "no source-image prerequisite for quote handoff");
    var quote = await db.Quotes.Include(q => q.Files).SingleAsync(q => q.RequoteIdempotencyKey == QuoteRecord.ReplyRequoteKeyPrefix + noImage.Id);
    Check(quote.Files.Count == 0 && !MockupPolicy.CanAutoEnqueue(quote, DateTime.UtcNow) &&
        MockupPolicy.CanQueueReplySourceReview(quote, DateTime.UtcNow) && MockupPolicy.Enqueue(quote)?.State == "NeedsReview",
        "no-image reply stays out of render queue with explicit review");
    var other = await db.Quotes.Include(q => q.Files).SingleAsync(q => q.RequoteIdempotencyKey == QuoteRecord.ReplyRequoteKeyPrefix + accepted.Id);
    // Even a copied locator in another mapped quote must not resolve a different reply's image.
    quote.Files.Add(new QuoteFileRecord { Kind = "customer_upload", OriginalFilename = "logo.png", Url = other.Files.Single().Url });
    await db.SaveChangesAsync();
    await RejectAsync(() => QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, quote.Files.Single().Url!, false, ct), "image cannot be read on behalf of another message");
    db.Remove(quote.Files.Single());
    await db.SaveChangesAsync();
}


// A marketing reply asking for a video is analyzed but does not create a neon-sign quote.
var videoAi = new ReplyTestAi(Change("VIDEO_REQUEST", video), video);
var videoService = new ReplyMessageAnalysis(factory, new ReplyTestMail(video, []), mailOptions, videoAi);
var videoAccepted = await videoService.AcceptAsync(inbound with { MessageId = "1003" }, ct) ?? throw new InvalidOperationException();
Check(await videoService.AnalyzeAsync(videoAccepted.Id, ct) && videoAi.Calls == 1, "analyze video-only reply without quote");
await using (var db = factory.CreateDbContext())
{
    Check(await db.Quotes.CountAsync() == 2, "video-only reply creates no quote");
    Check(await db.AiAnalyses.AnyAsync(x => x.MessageId == videoAccepted.Id && x.Intent == "KEEP_UNCHANGED" && x.Reason == "video_request"), "persist video-only negative mockup decision");
}

// Even when a conversation already points to a quote, do not inherit its fields or artwork.
long linkedId;
await using (var db = factory.CreateDbContext())
{
    var oldQuote = new QuoteRecord { ExternalId = 123, Files = [new QuoteFileRecord { Url = "https://example.invalid/old.png" }],
        Responses = [new QuoteResponseRecord { Label = "Preferred width", Value = "\"40 in\"" }] };
    var linked = new ZohoConversationMessage { IsInbound = true, ZohoMessageId = "1004", FolderId = "2",
        ReceivedAt = DateTime.UtcNow.AddMinutes(-1), State = InboundMessageState.ReplyAnalysisPending,
        Conversation = new ZohoConversation { ThreadId = "linked-test", Quote = oldQuote } };
    db.ZohoConversationMessages.Add(linked);
    await db.SaveChangesAsync();
    linkedId = linked.Id;
}
var linkedService = new ReplyMessageAnalysis(factory, new ReplyTestMail(font, []), mailOptions, new ReplyTestAi(Change("DESIGN_CHANGE", font), font));
Check(await linkedService.AnalyzeAsync(linkedId, ct), "linked conversation uses the same standalone reply path");
await using (var db = factory.CreateDbContext())
{
    var quote = await db.Quotes.Include(x => x.Files).Include(x => x.Responses).SingleAsync(q => q.RequoteIdempotencyKey == QuoteRecord.ReplyRequoteKeyPrefix + linkedId);
    using var payload = JsonDocument.Parse(quote.RawPayload);
    Check(quote.Files.Count == 0 && quote.Responses.Count == 7 &&
        JsonSerializer.Deserialize<string>(quote.Responses.Single(x => x.Label == "Preferred size & price range").Value) == ReplyQuoteMapper.DefaultSize &&
        !payload.RootElement.TryGetProperty("OriginalQuoteId", out _) &&
        await QuoteImageSourceResolver.RequiresTextLogoAsync(db, quote.Id, ct), "no old quote artwork, width or ID copied, font constraint preserved");
    Check(await db.Quotes.CountAsync() == 4, "linked case adds only one new quote and leaves original intact");
}

// Multiple verified files remain in order, even if the existing renderer uses one selected source.
var multipleService = new ReplyMessageAnalysis(factory, new ReplyTestMail(newVersion,
    [reference, reference with { Id = "test-ref-2", FileName = "reference 2.png" }]), mailOptions,
    new ReplyTestAi(Change("DESIGN_CHANGE", newVersion), newVersion));
var multiple = await multipleService.AcceptAsync(inbound with { MessageId = "1005", Sender = "customer@example.invalid" }, ct) ?? throw new InvalidOperationException();
Check(await multipleService.AnalyzeAsync(multiple.Id, ct), "multiple attachments preserved");
await using (var db = factory.CreateDbContext())
{
    var quote = await db.Quotes.Include(q => q.Files).Include(q => q.Responses).SingleAsync(q => q.RequoteIdempotencyKey == QuoteRecord.ReplyRequoteKeyPrefix + multiple.Id);
    Check(quote.Files.OrderBy(f => f.Position).Select(f => f.FileIndex).SequenceEqual(new[] { 0, 1 }) &&
        MockupPolicy.Sources(quote).Count == 2, "all verified candidates eligible in order");
    Check(JsonSerializer.Deserialize<string>(quote.Responses.Single(r => r.Label == "First Name").Value) == "" &&
        JsonSerializer.Deserialize<string>(quote.Responses.Single(r => r.Label == "Last Name").Value) == "", "do not invent customer names from email");
    var file = quote.Files.OrderBy(f => f.Position).Last();
    Check(ReplyDbImage.TryParse(file.Url, out var loc) && loc?.Filename == "reference 2.png" && file.Url!.Contains("%20"), "canonical filename escaping");
    file.Url += "&incomplete=1";
    await db.SaveChangesAsync();
    Check(MockupPolicy.CanAutoEnqueue(quote, DateTime.UtcNow) && MockupPolicy.Sources(quote).Count == 2 &&
        MockupPolicy.Enqueue(quote)?.State == "Pending", "legacy incomplete locator is an inventory hint, not a source veto");
    Check((await QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, file.Url!, false, ct)).Bytes.SequenceEqual(png),
        "legacy incomplete locator still reads verified bytes");
    quote.Files.Add(new QuoteFileRecord { Position = 2, Kind = "customer_upload", Url = "db://invalid", OriginalFilename = "bad.png" });
    quote.Files.Add(new QuoteFileRecord { Position = 3, Kind = "customer_upload", Url = file.Url.Replace("&incomplete=1", ""), OriginalFilename = file.OriginalFilename });
    Check(MockupPolicy.Sources(quote).Count == 2, "invalid metadata and duplicate flag variant do not taint the eligible set");
    // Both real fixture files are 1x1; neither is renderable.
    var rejected = new List<string>();
    var prepared = await QuoteImageSourceResolver.PrepareReplyCandidatesAsync(db, quote.Id,
        MockupPolicy.Sources(quote), _ => { }, ex => rejected.Add(ex.Rule), ct);
    Check(prepared.Count == 0 && rejected.Count == 2, "all unsuitable source bytes are rejected before paid work");
}
// Exact regression: an unresolved external signature plus a verified attached logo must not
// tag the real attachment as incomplete. A tiny inline/attachment candidate is skipped and
// the later good file's precise locator remains associated with its normalized bytes.
byte[] tinyPng;
using (var icon = new ImageMagick.MagickImage(ImageMagick.MagickColors.Black, 1, 1))
    tinyPng = icon.ToByteArray(ImageMagick.MagickFormat.Png);
byte[] largePng;
using (var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.Black, 64, 64))
    largePng = image.ToByteArray(ImageMagick.MagickFormat.Png);
var signatureReply = $"<div>{newVersion}<img src='https://example.invalid/signature.png'></div>";
Check(ReplyContentExtractor.ExtractLatestReply(signatureReply).HasUnresolvedImages, "fixture has ancillary unresolved image");
var mixedService = new ReplyMessageAnalysis(factory, new ReplyTestMail(signatureReply,
    [reference with { Id = "tiny-icon", FileName = "tiny.png", Content = tinyPng },
     reference with { Id = "real-logo", FileName = "real.png", ContentType = "application/octet-stream", Content = largePng }]),
    mailOptions, new ReplyTestAi(Change("DESIGN_CHANGE", newVersion), newVersion));
var mixedAccepted = await mixedService.AcceptAsync(inbound with { MessageId = "1006" }, ct) ?? throw new InvalidOperationException();
Check(await mixedService.AnalyzeAsync(mixedAccepted.Id, ct), "unresolved ancillary HTML does not prevent quote");
await using (var db = factory.CreateDbContext())
{
    var quote = await db.Quotes.Include(q => q.Files).SingleAsync(q => q.RequoteIdempotencyKey == QuoteRecord.ReplyRequoteKeyPrefix + mixedAccepted.Id);
    Check(quote.Files.Count == 2 && quote.Files.All(f => ReplyDbImage.TryParse(f.Url, out var locator) && locator?.Incomplete == false),
        "new payload never spreads a global incomplete marker to verified files");
    Check(MockupPolicy.CanAutoEnqueue(quote, DateTime.UtcNow), "valid mapped metadata is queued");
    var files = MockupPolicy.Sources(quote);
    var rejected = new List<string>();
    var prepared = await QuoteImageSourceResolver.PrepareReplyCandidatesAsync(db, quote.Id, files, _ => { },
        ex => rejected.Add(ex.Rule), ct);
    Check(prepared.Count == 1 && prepared[0].Url == files.Single(f => f.OriginalFilename == "real.png").Url &&
        rejected.SequenceEqual(new[] { "dimensions" }), "skip the tiny candidate and retain the exact good source URL");

    var good = await db.ZohoReplyImages.SingleAsync(i => i.MessageId == mixedAccepted.Id && i.FileName == "real.png");
    Check(good.ContentType == "image/png", "new generic-MIME body is stored under canonical image MIME");
    good.Content = [0, 1, 2, 3];
    await db.SaveChangesAsync();
    rejected.Clear();
    prepared = await QuoteImageSourceResolver.PrepareReplyCandidatesAsync(db, quote.Id, files, _ => { },
        ex => rejected.Add(ex.Rule), ct);
    Check(prepared.Count == 0 && rejected.Contains("reply_image_size_mismatch"), "corrupt bytes remain rejected despite tolerant inventory");
}
var original = new QuoteRecord { ExternalId = 12345, Object = "quote", Type = "custom_design", CreatedAt = DateTime.UtcNow,
    Files = [new QuoteFileRecord { Kind = "customer_upload", OriginalFilename = "logo.png", Url = "https://example.invalid/logo.png" }] };
Check(MockupPolicy.CanAutoEnqueue(original, DateTime.UtcNow) && MockupPolicy.Sources(original).Count == 1, "original HTTPS quote behavior retained");
Check(ReplyQuoteMapper.Sender("customer@example.invalid") == ("", "", "customer@example.invalid"), "sender email can be mapped without names");

var svgBytes = Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" width="128" height="128"><rect x="10" y="10" width="100" height="100" fill="#123456"/></svg>""");
var svgService = new ReplyMessageAnalysis(factory, new ReplyTestMail(plainReply,
    [reference with { Id = "svg-logo", FileName = "logo.svg", ContentType = "application/octet-stream", Content = svgBytes }]),
    mailOptions, new ReplyTestAi(Change("DESIGN_CHANGE", request), request));
var svgAccepted = await svgService.AcceptAsync(inbound with { MessageId = "1007" }, ct) ?? throw new InvalidOperationException();
Check(await svgService.AnalyzeAsync(svgAccepted.Id, ct), "SVG reply creates mapped quote");
await using (var db = factory.CreateDbContext())
{
    var quote = await db.Quotes.Include(q => q.Files).SingleAsync(q => q.RequoteIdempotencyKey == QuoteRecord.ReplyRequoteKeyPrefix + svgAccepted.Id);
    var files = MockupPolicy.Sources(quote);
    Check(files.Count == 1 && MockupPolicy.CanAutoEnqueue(quote, DateTime.UtcNow), "SVG mapped metadata enqueues");
    var raw = await QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, files[0].Url!, false, ct);
    Check(raw.Bytes.SequenceEqual(svgBytes) && raw.ContentType == "image/svg+xml", "SVG original bytes preserved");
    var preview = await QuoteImageSourceResolver.ReadReplyAsync(db, quote.Id, files[0].Url!, true, ct);
    Check(preview.ContentType == "image/png" && SourceConverter.Sniff(preview.Bytes, null) == "png", "SVG preview rasterized safely");
    var prepared = await QuoteImageSourceResolver.PrepareReplyCandidatesAsync(db, quote.Id, files, _ => { },
        ex => throw new InvalidOperationException("SVG source rejected: " + ex.Rule), ct);
    Check(prepared.Count == 1 && SourceConverter.Sniff(prepared[0].Source.Png, null) == "png", "SVG candidate becomes PNG");
}
Console.WriteLine("ReplyContent checks passed.");

static async Task RejectRuleAsync(Func<Task> action, string rule, string label)
{
    try { await action(); }
    catch (MockupDiagnosticException ex) { Check(ex.Rule == rule, label); return; }
    Check(false, label);
}

static async Task RejectAsync(Func<Task> action, string label)
{
    try { await action(); }
    catch (MockupDiagnosticException) { Check(true, label); return; }
    Check(false, label);
}


static void Check(bool value, string label)
{
    if (!value) throw new InvalidOperationException("FAIL: " + label);
    Console.WriteLine("PASS: " + label);
}

static async Task<(ZohoReplyImagesResult Result, List<string> Paths)> ReadImages(string body, InventoryItem[] inlineItems, InventoryItem[] attachments, string downloadMime = "image/png")
{
    using var handler = new FakeZohoHandler(inlineItems, attachments, downloadMime);
    using var http = new HttpClient(handler);
    var options = new ZohoMailOptions { AccountId = "1", FolderId = "2", AccessToken = "test-only" };
    var oauth = new ZohoOAuthClient(http, new ZohoOAuthOptions(), NullLogger<ZohoOAuthClient>.Instance);
    var client = new ZohoHttpClient(http, options, new ZohoAccessTokenProvider(oauth, options), NullLogger<ZohoHttpClient>.Instance);
    var result = await client.GetVerifiedReplyImagesAsync("1", "2", "42", body, CancellationToken.None);
    return (result, handler.Paths);
}

sealed record InventoryItem(string attachmentId, string? cid, string attachmentName, string contentType);

sealed class FakeZohoHandler(InventoryItem[] inlineItems, InventoryItem[] attachments, string downloadMime) : HttpMessageHandler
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
            response.Content.Headers.ContentType = new MediaTypeHeaderValue(downloadMime);
            return Task.FromResult(response);
        }
        throw new InvalidOperationException("Unexpected endpoint: " + uri);
    }

    private static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json")
    };
}

sealed class ReplyTestDbFactory : IDbContextFactory<CrmDbContext>
{
    private readonly DbContextOptions<CrmDbContext> options = new DbContextOptionsBuilder<CrmDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString(), new Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot()).Options;
    public CrmDbContext CreateDbContext() => new(options);
}

sealed class ReplyTestMail(string body, IReadOnlyList<ZohoReplyImagePayload> images) : IZohoReadClient
{
    public Task<ZohoMailContentResult> GetVerifiedReplyContentAsync(string folderId, string messageId, CancellationToken ct)
        => Task.FromResult(new ZohoMailContentResult(true, body));
    public Task<ZohoReplyImagesResult> GetVerifiedReplyImagesAsync(string accountId, string folderId, string messageId, string fullBody, CancellationToken ct)
        => Task.FromResult(new ZohoReplyImagesResult(images));
    public Task<IReadOnlyList<ZohoInboundEnvelope>> ReadAsync(ZohoPollingOptions options, CancellationToken ct) => throw new NotSupportedException();
    public Task<Stream> DownloadAttachmentAsync(string id, CancellationToken ct) => throw new NotSupportedException();
    public Task<ZohoMailResult> ReplyAsync(string messageId, string subject, string body, CancellationToken ct) => throw new NotSupportedException();
}

sealed class ReplyTestAi(AiDecision decision, string expectedText) : IConversationAi
{
    public int Calls { get; private set; }
    public Task<AiDecision> AnalyzeAsync(string summary, IReadOnlyList<string> turns, string product, IReadOnlyList<string> attachmentReferences, CancellationToken ct)
    {
        if (!turns.Last().EndsWith("body=" + expectedText, StringComparison.Ordinal) ||
            product.Contains("Existing quote ID", StringComparison.OrdinalIgnoreCase) || attachmentReferences.Count != 0)
            throw new Exception("AI must receive only the current reply text for intent and no original quote or attachments");
        Calls++;
        return Task.FromResult(decision);
    }
}

sealed class RejectPublicSource : IQuoteSourcePort
{
    public Task<byte[]> DownloadAsync(string url, CancellationToken ct) => throw new Exception("DB image must never use HTTP");
}
