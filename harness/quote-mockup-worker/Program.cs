using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using ShopifyCrm.Models;
using ShopifyCrm.Services;

// Explicit opt-in only. Create and drop a randomly named disposable PostgreSQL database;
// never open the application's configured Crm database or call external services.
var adminString = Environment.GetEnvironmentVariable("SHOPIFYCRM_TEST_POSTGRES");
if (string.IsNullOrWhiteSpace(adminString))
    throw new InvalidOperationException("Set SHOPIFYCRM_TEST_POSTGRES to a local test PostgreSQL admin connection (CREATE DATABASE privilege).");

var database = "mockup_worker_test_" + Guid.NewGuid().ToString("N");
var adminBuilder = new NpgsqlConnectionStringBuilder(adminString) { Pooling = false };
var testBuilder = new NpgsqlConnectionStringBuilder(adminString) { Database = database, Pooling = false };
await using var admin = new NpgsqlConnection(adminBuilder.ConnectionString);
await admin.OpenAsync();
await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", admin))
    await create.ExecuteNonQueryAsync();
try
{
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddDbContext<CrmDbContext>(options => options.UseNpgsql(testBuilder.ConnectionString));
    services.AddSingleton(new ClarificationEmailOptions());
    services.AddScoped<ClarificationEmail>();
    var processor = new RecordingProcessor();
    services.AddSingleton<IQuoteMockupProcessor>(processor);
    // No SignCustomiserApi, QuoteSyncOptions, OpenAI, Shopify or Zoho services.
    await using var provider = services.BuildServiceProvider();
    var scopes = provider.GetRequiredService<IServiceScopeFactory>();
    var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Crm"] = testBuilder.ConnectionString,
        ["QuoteSync:Enabled"] = "false"
    }).Build();
    var options = new QuoteMockupWorkerOptions { PollIntervalSeconds = 1 };
    using var worker = new QuoteMockupWorker(scopes, options, config, NullLogger<QuoteMockupWorker>.Instance);

    var now = DateTime.UtcNow;
    var recent = Vendor(101, now.AddMinutes(-10));
    var expired = Vendor(102, now.AddHours(-2));
    var reply = Reply(201, now.AddDays(-2));
    var incomplete = Reply(202, now.AddMinutes(-10), incomplete: true);
    var noSource = Reply(203, now.AddMinutes(-10));
    noSource.Files.Clear();
    var future = Reply(204, now.AddHours(2));
    var reviewed = Reply(205, now.AddMinutes(-10));
    reviewed.History.Add(new QuoteStatusChange
    {
        OldStatus = QuoteStatus.NewlySynced, NewStatus = QuoteStatus.NewlySynced,
        Actor = "Operator", ChangedAt = now, Notes = "Manual review"
    });
    var locked = Reply(206, now.AddMinutes(-10));
    var legacy = OldReview(Reply(208, now.AddDays(-1), incomplete: true));
    var legacyClaimed = OldReview(Reply(209, now.AddDays(-1), incomplete: true));
    legacyClaimed.Mockup!.Revision = 1;
    var legacyWithArtifact = OldReview(Reply(210, now.AddDays(-1), incomplete: true));
    legacyWithArtifact.Mockup!.Artifacts.Add(new MockupArtifact { Key = "retained", Png = [1, 2, 3] });
    var legacyManual = OldReview(Reply(211, now.AddDays(-1), incomplete: true));
    legacyManual.History.Add(new QuoteStatusChange
    {
        OldStatus = QuoteStatus.Accepted, NewStatus = QuoteStatus.Accepted,
        Actor = "Operator", ChangedAt = now, Notes = "Manual review"
    });
    await using (var scope = scopes.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        await db.Database.EnsureCreatedAsync();
        db.Quotes.AddRange(recent, expired, reply, incomplete, noSource, future, reviewed, locked,
            legacy, legacyClaimed, legacyWithArtifact, legacyManual);
        await db.SaveChangesAsync();
    }

    QuoteRecord mimeLegacy, mimeAfterIncomplete, mimeCorrupt, mimeManual, mimeArtifact;
    await using (var scope = scopes.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        mimeLegacy = await SeedMimeReviewAsync(db, "mime-normal");
        mimeAfterIncomplete = await SeedMimeReviewAsync(db, "mime-recovered-inventory", afterIncomplete: true);
        mimeCorrupt = await SeedMimeReviewAsync(db, "mime-corrupt", corrupt: true);
        mimeManual = await SeedMimeReviewAsync(db, "mime-manual", manual: true);
        mimeArtifact = await SeedMimeReviewAsync(db, "mime-artifact", artifact: true);
    }
    var mimeJobId = mimeLegacy.Mockup!.Id;
    var mimeAfterIncompleteJobId = mimeAfterIncomplete.Mockup!.Id;
    var legacyJobId = legacy.Mockup!.Id;
    // Two overlapping scans cannot duplicate jobs. A busy quote is deferred, not a
    // global blocker. Holding the old vendor advisory lock must not stop the scan.
    using var second = new QuoteMockupWorker(scopes, options, config, NullLogger<QuoteMockupWorker>.Instance);
    await using (var scope = scopes.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        _ = await db.Quotes.FromSqlInterpolated($"SELECT * FROM \"Quotes\" WHERE \"Id\" = {locked.Id} FOR UPDATE").SingleAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(831904672192)");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Task.WhenAll(worker.EnqueueRecentAsync(timeout.Token), second.EnqueueRecentAsync(timeout.Token));
        await CheckState(locked.Id, QuoteStatus.NewlySynced, null);
        await tx.CommitAsync();
    }
    await worker.EnqueueRecentAsync(CancellationToken.None);
    await second.EnqueueRecentAsync(CancellationToken.None);

    await CheckState(recent.Id, QuoteStatus.CreatingMockup, "Pending");
    await CheckState(expired.Id, QuoteStatus.NewlySynced, null);
    await CheckState(reply.Id, QuoteStatus.CreatingMockup, "Pending");
    await CheckState(incomplete.Id, QuoteStatus.CreatingMockup, "Pending");
    await CheckState(noSource.Id, QuoteStatus.Accepted, "NeedsReview");
    await CheckState(legacy.Id, QuoteStatus.CreatingMockup, "Pending");
    await CheckState(legacyClaimed.Id, QuoteStatus.Accepted, "NeedsReview");
    await CheckState(legacyWithArtifact.Id, QuoteStatus.Accepted, "NeedsReview");
    await CheckState(legacyManual.Id, QuoteStatus.Accepted, "NeedsReview");
    await using (var scope = scopes.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var recovered = await db.QuoteMockups.AsNoTracking().SingleAsync(m => m.QuoteRecordId == legacy.Id);
        Check(recovered.Id == legacyJobId && recovered.Revision == 1 &&
            JsonSerializer.Deserialize<MockupDocument>(recovered.Document, MockupPolicy.Json)!.SourceUrl!.EndsWith("&incomplete=1"),
            "legacy review reopened once, same ID and untouched original locator");
    }
    await CheckState(future.Id, QuoteStatus.NewlySynced, null);
    await CheckState(reviewed.Id, QuoteStatus.NewlySynced, null);
    await CheckState(locked.Id, QuoteStatus.CreatingMockup, "Pending");
    await CheckState(mimeLegacy.Id, QuoteStatus.CreatingMockup, "Pending");
    await CheckState(mimeAfterIncomplete.Id, QuoteStatus.CreatingMockup, "Pending");
    await CheckState(mimeCorrupt.Id, QuoteStatus.Accepted, "NeedsReview");
    await CheckState(mimeManual.Id, QuoteStatus.Accepted, "NeedsReview");
    await CheckState(mimeArtifact.Id, QuoteStatus.Accepted, "NeedsReview");
    await using (var scope = scopes.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var first = await db.QuoteMockups.AsNoTracking().SingleAsync(m => m.QuoteRecordId == mimeLegacy.Id);
        var secondLegacy = await db.QuoteMockups.AsNoTracking().SingleAsync(m => m.QuoteRecordId == mimeAfterIncomplete.Id);
        Check(first.Id == mimeJobId && first.Revision == 3 && secondLegacy.Id == mimeAfterIncompleteJobId && secondLegacy.Revision == 4,
            "generic-MIME pre-provider review recovered exactly once in the original job");
        Check(JsonSerializer.Deserialize<MockupDocument>(first.Document, MockupPolicy.Json)?.Failure == null &&
            JsonSerializer.Deserialize<MockupDocument>(secondLegacy.Document, MockupPolicy.Json)?.Failure == null,
            "only review checkpoint cleared for processing");
        Check(await db.ZohoReplyImages.CountAsync(i => i.ContentType == "application/octet-stream") == 5,
            "legacy image metadata stays unchanged");
    }

    // The hosted loop also enqueues and drains new replies independently of API config.
    var newlyCreated = Reply(207, DateTime.UtcNow);
    await using (var scope = scopes.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        db.Quotes.Add(newlyCreated);
        await db.SaveChangesAsync();
    }
    await worker.StartAsync(CancellationToken.None);
    try
    {
        await processor.StepCalled.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
    finally
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await worker.StopAsync(timeout.Token);
    }
    await CheckState(newlyCreated.Id, QuoteStatus.CreatingMockup, "Pending");
    Check(processor.RetryCalled, "existing retry path invoked before draining");
    await using (var scope = scopes.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        Check(await db.QuoteMockups.CountAsync() == 15, "exactly one job per eligible quote across multiple scans");
        Check(!await db.QuoteSyncStates.AnyAsync(), "mockup worker never initializes or writes the sync checkpoint");
    }
    // A successful vendor sync still only imports/checkpoints; it does not enqueue.
    var vendorOptions = new QuoteSyncOptions { Enabled = true, ApiKey = "test", Store = "test" };
    var vendorBody = JsonSerializer.Serialize(new
    {
        data = new[]
        {
            new
            {
                id = 301, @object = "quote", type = "custom_design", submission_number = 1,
                customiser_id = 1, form_id = 1, created_at = DateTime.UtcNow.ToString("O"),
                responses = Array.Empty<object>(),
                files = new[] { new { url = "https://example.com/vendor.png", kind = "customer_upload", field_id = "image", original_filename = "vendor.png", file_index = 0 } }
            }
        },
        pagination = new { has_more = false }
    });
    using var vendorHttp = new HttpClient(new StubApiHandler(vendorBody));
    var syncServices = new ServiceCollection();
    syncServices.AddDbContext<CrmDbContext>(o => o.UseNpgsql(testBuilder.ConnectionString));
    syncServices.AddSingleton(new SignCustomiserApi(vendorHttp, vendorOptions));
    await using var syncProvider = syncServices.BuildServiceProvider();
    using var sync = new QuoteSyncWorker(syncProvider.GetRequiredService<IServiceScopeFactory>(), vendorOptions, config, NullLogger<QuoteSyncWorker>.Instance);
    await sync.RunOnceAsync(CancellationToken.None);
    // Exercise the existing-quote update path too, which now locks the quote row.
    await sync.RunOnceAsync(CancellationToken.None);
    long vendorId;
    await using (var scope = scopes.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var imported = await db.Quotes.AsNoTracking().SingleAsync(q => q.ExternalId == 301);
        vendorId = imported.Id;
        Check(await db.QuoteSyncStates.AnyAsync(x => x.CompletedThrough != null), "vendor checkpoint committed");
    }
    await CheckState(vendorId, QuoteStatus.NewlySynced, null);
    await worker.EnqueueRecentAsync(CancellationToken.None);
    await CheckState(vendorId, QuoteStatus.CreatingMockup, "Pending");
    Console.WriteLine("QuoteMockupWorker regression checks passed.");

    async Task CheckState(long quoteId, QuoteStatus status, string? state)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var quote = await db.Quotes.AsNoTracking().Include(q => q.Mockup).SingleAsync(q => q.Id == quoteId);
        Check(quote.Status == status && quote.Mockup?.State == state, $"quote {quoteId}: expected {status}/{state}");
    }
}
finally
{
    await using var drop = new NpgsqlCommand($"DROP DATABASE \"{database}\"", admin);
    await drop.ExecuteNonQueryAsync();
}

static QuoteRecord Vendor(int id, DateTime createdAt) => new()
{
    ExternalId = id, Object = "quote", Type = "custom_design", CreatedAt = createdAt,
    FirstSyncedAt = createdAt, LastSyncedAt = createdAt,
    Files = [new() { Kind = "customer_upload", Url = "https://example.com/logo.png", OriginalFilename = "logo.png" }]
};

static QuoteRecord Reply(long messageId, DateTime createdAt, bool incomplete = false) => new()
{
    ExternalId = 0, Object = "requote", Type = "re_design", CreatedAt = createdAt,
    FirstSyncedAt = createdAt, LastSyncedAt = createdAt,
    RequoteIdempotencyKey = QuoteRecord.ReplyRequoteKeyPrefix + messageId,
    Files = [new() { Kind = "customer_upload", Url = new ReplyDbImage(messageId, "logo.png", new string('a', 64), incomplete).Url, OriginalFilename = "logo.png" }]
};

static QuoteRecord OldReview(QuoteRecord quote)
{
    // Exact old worker behavior: review-only timeline and empty document, no provider calls.
    JobTimeline.Add(quote, "enqueue", "review");
    quote.Mockup = new QuoteMockup
    {
        Quote = quote, State = "NeedsReview",
        Document = JsonSerializer.Serialize(new MockupDocument(), MockupPolicy.Json)
    };
    QuoteWorkflow.Change(quote, QuoteStatus.Accepted,
        "Ảnh tham chiếu từ Reply thiếu, không hợp lệ hoặc vượt giới hạn tối đa 6 ảnh. Cần đối chiếu thủ công.");
    return quote;
}

static async Task<QuoteRecord> SeedMimeReviewAsync(CrmDbContext db, string tag,
    bool afterIncomplete = false, bool corrupt = false, bool manual = false, bool artifact = false)
{
    var now = DateTime.UtcNow;
    // Real persisted image identity, membership and hash; no real provider calls.
    var message = new ZohoConversationMessage
    {
        Conversation = new ZohoConversation { ThreadId = tag }, ZohoMessageId = tag,
        IsInbound = true, FolderId = "2", ReceivedAt = now.AddMinutes(-3),
        State = InboundMessageState.ReplyAnalysisCompleted
    };
    db.ZohoConversationMessages.Add(message);
    await db.SaveChangesAsync();
    byte[] png;
    using (var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.Black, 64, 64))
        png = image.ToByteArray(ImageMagick.MagickFormat.Png);
    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)).ToLowerInvariant();
    var storedBytes = (byte[])png.Clone();
    if (corrupt) storedBytes[^1] ^= 1;
    var source = new ZohoReplyImageRecord
    {
        MessageId = message.Id, ZohoMessageId = tag, FolderId = "2", Kind = "attachment", AttachmentId = "1",
        FileName = "logo.png", ContentType = "application/octet-stream", Content = storedBytes,
        Sha256 = hash, Size = png.LongLength
    };
    db.ZohoReplyImages.Add(source);
    await db.SaveChangesAsync();
    db.AiAnalyses.Add(new AiAnalysis { MessageId = message.Id, Intent = "CREATE_MOCKUP",
        ImageReferences = JsonSerializer.Serialize(new[] { source.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) }) });

    var quote = Reply(message.Id, now.AddMinutes(-2), afterIncomplete);
    quote.Files[0].Url = new ReplyDbImage(source.Id, "logo.png", hash, afterIncomplete).Url;
    if (afterIncomplete)
    {
        OldReview(quote);
        var reopened = MockupPolicy.Enqueue(quote)!;
        quote.Mockup!.Document = reopened.Document;
        quote.Mockup.State = "Pending";
        quote.Mockup.Revision = 1;
        QuoteWorkflow.Change(quote, QuoteStatus.CreatingMockup,
            "Legacy incomplete reply source requeued; each image will be verified before planning.");
    }
    else
    {
        quote.Mockup = MockupPolicy.Enqueue(quote)!;
        QuoteWorkflow.Change(quote, QuoteStatus.CreatingMockup, "Local mockup queued; no Shopify product created.");
    }
    db.Quotes.Add(quote);
    await db.SaveChangesAsync();

    // Exact previous processor sequence: claim, plan start, local source rejection,
    // review. No artifact or paid request was created.
    var job = quote.Mockup!;
    JobTimeline.Add(db, quote.Id, "plan", "started");
    JobTimeline.AddFailure(db, quote.Id, new("plan", "skipped", Code: "reply_source_rejected",
        Step: "source-download", Field: "source", Rule: "reply_image_integrity", JobId: job.Id));
    JobTimeline.AddFailure(db, quote.Id, new("plan", "review", Code: "reply_no_usable_source",
        Step: "source-selection", Field: "source", Rule: "reply_no_usable_source", JobId: job.Id));
    var doc = JsonSerializer.Deserialize<MockupDocument>(job.Document, MockupPolicy.Json)!;
    doc.Failure = new("plan", null, "reply_no_usable_source");
    job.State = "NeedsReview";
    job.Revision += 2;
    job.Document = JsonSerializer.Serialize(doc, MockupPolicy.Json);
    QuoteWorkflow.Change(quote, QuoteStatus.Accepted,
        "Không có ảnh tham chiếu từ Reply vượt qua kiểm tra binary và định dạng. Cần đối chiếu thủ công.");
    if (manual)
        quote.History.Add(new QuoteStatusChange { OldStatus = QuoteStatus.Accepted, NewStatus = QuoteStatus.Accepted,
            Actor = "Operator", ChangedAt = now, Notes = "Manual review" });
    if (artifact)
        db.MockupArtifacts.Add(new MockupArtifact { QuoteMockupId = job.Id, Key = "retained", Png = [1] });
    await db.SaveChangesAsync();
    return quote;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class RecordingProcessor : IQuoteMockupProcessor
{
    public TaskCompletionSource<bool> StepCalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool RetryCalled { get; private set; }
    public Task<string> RunManualAsync(long quoteId, CancellationToken ct) => throw new NotSupportedException();
    public Task RetryProductsAsync(CancellationToken ct)
    {
        RetryCalled = true;
        return Task.CompletedTask;
    }
    public Task<bool> StepAsync(CancellationToken ct, long? quoteId = null)
    {
        StepCalled.TrySetResult(true);
        return Task.FromResult(false);
    }
}

sealed class StubApiHandler(string body) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
}
