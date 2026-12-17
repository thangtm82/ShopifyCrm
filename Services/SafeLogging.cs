
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;
using Serilog.Formatting.Json;
using Serilog.Formatting;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using ShopifyCrm.Models;
using ShopifyCrm.Migrations;

namespace ShopifyCrm.Services;

// This boundary rebuilds EVERY event before either sink sees it. No message, arbitrary
// property, scope, Exception.ToString(), Message or Data crosses it (including framework logs).
public static class SafeLogging
{
    public const string DescriptionValidationExhaustedTemplate = "Description validation exhausted for quote {QuoteId}, job {JobId}, step {Step}, code {Code}, rules {RuleCodes}, initial rules {InitialRuleCodes}.";
    public const long FileSizeLimit = 10 * 1024 * 1024;
    public const int RetainedFiles = 14;
    public static string LogPath => Path.Combine(AppContext.BaseDirectory, "Logs", "shopifycrm-.jsonl");
    public static string AppErrorLogPath => Path.Combine(AppContext.BaseDirectory, "Logs", "shopifycrm-errors-.jsonl");
    public static string ZohoErrorLogPath => Path.Combine(AppContext.BaseDirectory, "Logs", "zoho-errors-.jsonl");
    // Restricted sink: raw exception text can contain secrets, PII, provider payloads and local paths.
    public static string RawExceptionLogPath => Path.Combine(AppContext.BaseDirectory, "Logs", "raw-exceptions-.jsonl");

    public static Serilog.ILogger Create(string? path = null, string? rawExceptionPath = null, bool rawExceptionOptIn = false)
    {
        var configuration = new LoggerConfiguration();
        if (rawExceptionOptIn)
            configuration = configuration.WriteTo.Sink(new RawExceptionSink(new LoggerConfiguration()
                .WriteTo.File(new JsonFormatter(), rawExceptionPath ?? RawExceptionLogPath,
                    rollingInterval: RollingInterval.Day, fileSizeLimitBytes: FileSizeLimit,
                    rollOnFileSizeLimit: true, retainedFileCountLimit: RetainedFiles, buffered: false)
                .CreateLogger()));
        return configuration
            .WriteTo.Sink(new SafeSink(new LoggerConfiguration()
                .WriteTo.Console(new JsonFormatter())
                .WriteTo.File(new JsonFormatter(), path ?? LogPath, rollingInterval: RollingInterval.Day,
                    fileSizeLimitBytes: FileSizeLimit, rollOnFileSizeLimit: true,
                    retainedFileCountLimit: RetainedFiles, buffered: false)
                .CreateLogger()))
            .WriteTo.Sink(new SafeSink(new LoggerConfiguration()
                .WriteTo.File(new AllowlistJsonFormatter(), AppErrorLogPath, rollingInterval: RollingInterval.Day,
                    fileSizeLimitBytes: FileSizeLimit, rollOnFileSizeLimit: true,
                    retainedFileCountLimit: RetainedFiles, buffered: false)
                .CreateLogger(), appErrorOnly: true))
            .WriteTo.Sink(new SafeSink(new LoggerConfiguration()
                .WriteTo.File(new AllowlistJsonFormatter(), ZohoErrorLogPath, rollingInterval: RollingInterval.Day,
                    fileSizeLimitBytes: FileSizeLimit, rollOnFileSizeLimit: true,
                    retainedFileCountLimit: RetainedFiles, buffered: false)
                .CreateLogger(), zohoOnly: true))
            .CreateLogger();
    }

    public static string SerializeAllowlistedForTest(LogEvent logEvent)
    {
        using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        new AllowlistJsonFormatter().Format(logEvent, writer);
        return writer.ToString();
    }

    public static void RecordDatabaseMigrationFailure(Serilog.ILogger logger, Exception error, bool configuredOptIn = false, string? correlationId = null, string? fatalCorrelationId = null)
    {
        var app = typeof(CrmDbContext).Assembly;
        var migrations = app;
        var names = migrations.GetTypes().Where(t => t.GetCustomAttributes(typeof(MigrationAttribute), false).Length != 0)
            .Select(t => t.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        logger.ForContext("EventKind", "DatabaseMigrationFailed").ForContext("CorrelationId", correlationId ?? fatalCorrelationId ?? Guid.NewGuid().ToString("N")).ForContext("FatalCorrelationId", fatalCorrelationId ?? correlationId ?? "unlinked").ForContext("ConfiguredOptIn", configuredOptIn).ForContext("FatalTerminationReason", "migration_failed").ForContext("ExceptionCategory", ZohoPollDiagnostics.FailureCode(error)).Error("Database migration failed at {Step} with code {Code}.", "startup", "migration_pending_model_changes",
            "CorrelationId", correlationId ?? fatalCorrelationId ?? Guid.NewGuid().ToString("N"), "AppVersion", app.GetName().Version?.ToString() ?? "unknown",
            "AssemblyName", app.GetName().Name ?? "unknown", "AssemblyPath", app.Location, "AssemblySha256", Sha(app.Location),
            "MigrationAssemblyName", migrations.GetName().Name ?? "unknown", "MigrationAssemblyVersion", migrations.GetName().Version?.ToString() ?? "unknown",
            "MigrationAssemblyPath", migrations.Location, "MigrationAssemblySha256", Sha(migrations.Location), "DbContextType", typeof(CrmDbContext).FullName!,
            "Provider", "Npgsql", "ProviderVersion", typeof(Npgsql.NpgsqlConnection).Assembly.GetName().Version?.ToString() ?? "unknown",
            "Environment", Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production", "MigrationCount", names.Length,
            "MigrationNames", string.Join(",", names), "ModelFingerprint", Sha(app.Location),
            "ExceptionType", error.GetType().FullName ?? "unknown", "ExceptionHResult", error.HResult,
            "ExceptionCategory", ZohoPollDiagnostics.FailureCode(error), "ConfiguredOptIn", configuredOptIn, "FatalTerminationReason", "migration_failed", "FatalCorrelationId", fatalCorrelationId ?? "unlinked");
    }
    public static void RecordDatabaseMigrationCompleted(Serilog.ILogger logger, bool configuredOptIn, long elapsedMs, int appliedCount = 0, string? correlationId = null) =>
        logger.Information("Database migration completed at {Step}.", "startup", "EventKind", "DatabaseMigrationCompleted", "CorrelationId", correlationId ?? Guid.NewGuid().ToString("N"), "ConfiguredOptIn", configuredOptIn, "AppliedMigrationCount", Math.Max(0, appliedCount), "ElapsedMs", Math.Max(0, elapsedMs));

    public static void RecordApplicationTerminated(Serilog.ILogger logger, Exception error, string correlationId, string reason = "startup_exception") =>
        logger.ForContext("EventKind", "ApplicationTerminated").ForContext("CorrelationId", correlationId).ForContext("FatalTerminationReason", reason).ForContext("ExceptionCategory", ZohoPollDiagnostics.FailureCode(error)).Fatal(error, "Application terminated at {Step}.", "startup");
    private static string Sha(string path) { if (!File.Exists(path)) return "unavailable"; using var s = File.OpenRead(path); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)).ToLowerInvariant(); }
    private static string InnerChain(Exception e) { var parts = new List<string>(); for (var x = e; x is not null; x = x.InnerException) parts.Add($"{x.GetType().FullName}:{x.HResult}:{Redact(x.Message)}"); return string.Join(" | ", parts); }
    private static string Redact(string value) => System.Text.RegularExpressions.Regex.Replace(value, "(?i)(password|secret|token|api[- ]?key|connection(string)?|credential)\\s*[:=]\\s*[^;\\s]+", "$1=[REDACTED]");

    public static Serilog.ILogger CreateForTest(ILogEventSink sink, ILogEventSink? zohoErrorSink = null, ILogEventSink? appErrorSink = null)
    {
        var configuration = new LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(new SafeSink(sink));
        if (appErrorSink is not null) configuration = configuration.WriteTo.Sink(new SafeSink(appErrorSink, appErrorOnly: true));
        if (zohoErrorSink is not null) configuration = configuration.WriteTo.Sink(new SafeSink(zohoErrorSink, zohoOnly: true));
        return configuration.CreateLogger();
    }

    // Public Create already routes events through isolated sinks. Wrapping its output in SafeSink
    // would strip Exception before RawExceptionSink sees it, defeating restricted raw capture.
    private static Serilog.ILogger Create(Logger output) => output;

    private sealed class RawExceptionSink(ILogEventSink output) : ILogEventSink
    {
        public void Emit(LogEvent source)
        {
            if (source.Exception is null) return;
            output.Emit(source);
        }
    }

    private sealed class SafeSink(ILogEventSink output, bool zohoOnly = false, bool appErrorOnly = false) : ILogEventSink
    {
        private static readonly MessageTemplate Template = new MessageTemplateParser().Parse("Diagnostic event (unsafe text omitted)");
        private static readonly MessageTemplate EmptyTemplate = new MessageTemplateParser().Parse("");
        private static readonly HashSet<string> Steps = new(StringComparer.Ordinal)
        {
            "startup", "shutdown", "sync", "process-mockups", "run-manual", "clarification-email",
            "job-read", "source-download", "source-prepare", "planning-request", "plan-policy", "description-request", "description-policy",
            "generation-output", "verification-request", "verification-parse", "queue-product",
            "deserialize", "eligibility", "publication-preflight", "load-quote", "customer-email",
            "logo-name", "load-artifacts", "select-images", "resolve-shopify", "prepare-claim",
            "claim", "attach", "creation-timeline", "quote-workflow", "shopify-create", "record-result",
            "save-product", "publication-provider", "publication-save", "generation-reference",
            "generation-request", "failure-persistence", "productSet", "publication", "upload",
            "collections", "resolve-publications", "publish", "token", "collectionMembership",
            "publications", "publishablePublish", "stagedUploadsCreate"
        };
        private static readonly HashSet<string> States = new(StringComparer.Ordinal)
        {
            "Pending", "Ready", "VerifyPending", "PlanningInFlight", "GenerationInFlight",
            "VerificationInFlight", "ProductPending", "ProductPublishPending", "ProductCreating",
            "ProductPublishing", "ProductNeedsReview", "ProductPublishNeedsReview", "ProductCreated",
            "MockupFailed", "ProductFailed", "Clarification", "NeedsReview"
        };
        public void Emit(LogEvent source)
        {
            if (appErrorOnly && source.Level < LogEventLevel.Error &&
                !(source.MessageTemplate.Text == "Database migration completed at {Step}.")) return;
            // Exact reviewed templates identify events; caller-supplied EventKind is never trusted.
            var kind = source.MessageTemplate.Text switch
            {
                DescriptionValidationExhaustedTemplate => "DescriptionValidationExhausted",
                "Zoho reply runtime phase. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {MessageIdPresent} {FolderIdPresent} {ConversationIdPresent} {QuoteIdPresent} {ElapsedMs}" => "ZohoReplyRuntimePhase",
                "Zoho reply runtime result. {CorrelationId} {Component} {Stage} {Operation} {ContentFetchResult} {PersistInboundResult} {ImageFetchResult} {ImagePersistResult} {ElapsedMs}" => "ZohoReplyRuntimeResult",
                "Zoho reply runtime phase failed. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ExceptionType} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {MessageIdPresent} {FolderIdPresent} {ConversationIdPresent} {QuoteIdPresent} {ElapsedMs}" => "ZohoReplyRuntimeFailure",
                "Zoho reply row failed. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ElapsedMs}" => "ZohoReplyRuntimeFailure",
                "Zoho reply worker cycle completed. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {ElapsedMs}" => "ZohoReplyRuntimePhase",
                "Zoho reply worker poll failed. Event=ZohoPollFailed {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ErrorType} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {ElapsedMs}" => "ZohoReplyRuntimeFailure",
                "Application starting at {Step}." => "ApplicationStarting",
                "Application stopping at {Step}." => "ApplicationStopping",
                "Application terminated at {Step}." => "ApplicationTerminated",
                "Database migration failed at {Step} with code {Code}." => "DatabaseMigrationFailed",
                "Database migration completed at {Step}." => "DatabaseMigrationCompleted",
                "Quote sync disabled." => "SyncDisabled",
                "Quote sync requires API key, single store identity, HTTPS API URL and Crm connection string. Sync stopped." => "SyncConfigurationInvalid",
                "Quote sync window completed." => "SyncWindowCompleted",
                "Quote sync failed ({ErrorType}); checkpoint unchanged. Next scheduled run retries." => "SyncFailed",
                "Mockup processing stopped at step {Step} ({ErrorType}); uncertain in-flight work requires review." => "MockupProcessingStopped",
                "Clarification email sent for quote {QuoteId}, job {JobId}." => "ClarificationEmailSent",
                "Clarification email failed for quote {QuoteId}, job {JobId}, state {State}, step {Step}; clarification retained. Inspect delivery state before retry; InFlight must not be resent automatically." => "ClarificationEmailFailed",
                "Mockup planning needs clarification for quote {QuoteId}, job {JobId}." => "PlanningNeedsClarification",
                "Job {JobId} failed at {State} ({ErrorType}); persisted for manual review." => "FailurePersisted",
                "Processor failed for quote {QuoteId}, job {JobId}, state {State}, step {Step}." => "ProcessorFailed",
                "Failure persistence failed for quote {QuoteId}, job {JobId}, state {State}, step {Step}." => "FailurePersistenceFailed",
                "Product review failed for quote {QuoteId}, job {JobId}, state {State}, step {Step}." => "ProductReviewFailed",
                "Product creation failed for quote {QuoteId}, job {JobId}, state {State}, step {Step} ({ErrorType})." => "ProductCreationFailed",
                "Manual mockup processing failed for quote {QuoteId}, step {Step} ({ErrorType})." => "ManualMockupProcessingFailed",
                "Shopify operation failed at step {Step}, product {ProductId} ({ErrorType})." => "ShopifyOperationFailed",
                _ => source.Exception is null ? "Unclassified" : "ApplicationException"
            };
            var properties = new List<LogEventProperty> { new("EventKind", new ScalarValue(kind)) };
            foreach (var key in new[] { "QuoteId", "JobId" })
                if (source.Properties.TryGetValue(key, out var id) && id is ScalarValue { Value: long or int })
                    properties.Add(new(key, id));
            if (kind == "DatabaseMigrationFailed")
                properties.Add(new("Code", new ScalarValue("migration_pending_model_changes")));
            foreach (var key in new[] { "CorrelationId", "FatalCorrelationId", "ConfiguredOptIn", "FatalTerminationReason", "ExceptionCategory" })
                if (source.Properties.TryGetValue(key, out var safeValue) && safeValue is ScalarValue scalar && (scalar.Value is string || scalar.Value is bool))
                    properties.Add(new(key, safeValue));
            foreach (var (key, allowed) in new[] { ("Step", Steps), ("State", States) })
                if (source.Properties.TryGetValue(key, out var value) && value is ScalarValue { Value: string text } && allowed.Contains(text))
                    properties.Add(new(key, value));
            if (kind == "DescriptionValidationExhausted")
            {
                properties.Add(new("Code", new ScalarValue("validation_exhausted")));
                foreach (var key in new[] { "RuleCodes", "InitialRuleCodes" })
                {
                    var codes = source.Properties.TryGetValue(key, out var value) && value is SequenceValue sequence
                        ? sequence.Elements.Select(v => v is ScalarValue { Value: string code } ? code : "validation_failed") : null;
                    properties.Add(new(key, new SequenceValue(ListingValidation.SafeCodes(codes).Select(c => new ScalarValue(c)))));
                }
                foreach (var key in new[] { "RuleFindings", "InitialRuleFindings" })
                {
                    var findings = source.Properties.TryGetValue(key, out var value) && value is SequenceValue sequence
                        ? sequence.Elements.OfType<StructureValue>().Select(v => v.Properties.ToDictionary(p => p.Name, p => p.Value is ScalarValue { Value: string s } ? s : "")).Select(v => v.TryGetValue("Code", out var c) && v.TryGetValue("Term", out var t) ? new ListingFinding(c, t) : null).Where(v => v != null).Cast<ListingFinding>() : [];
                    properties.Add(new(key, new SequenceValue(ListingValidation.SafeFindings(findings).Select(f => new StructureValue(new[] { new LogEventProperty("Code", new ScalarValue(f.Code)), new LogEventProperty("Term", new ScalarValue(f.Term)) }, null)))));
                }
            }
            // Source categories are reduced to known components; HttpClient names can contain URLs.
            var category = source.Properties.TryGetValue("SourceContext", out var context) && context is ScalarValue { Value: string name }
                ? name switch
                {
                    "ShopifyCrm.Services.QuoteMockupProcessor" => "QuoteMockupProcessor",
                    "ShopifyCrm.Services.QuoteSyncWorker" => "QuoteSyncWorker",
                    "ShopifyCrm.Services.ClarificationEmail" => "ClarificationEmail",
                    "ShopifyCrm.Services.ShopifyGraphQL" => "ShopifyGraphQL",
                    "ShopifyCrm.Controllers.QuotesController" => "QuotesController",
                    "ShopifyCrm.Services.ZohoConversationPoller" => "ZohoConversationPoller",
                    "ShopifyCrm.Services.ZohoReplyRuntime" or "ShopifyCrm.Services.ZohoReplyWorker" => "ZohoReplyRuntime",

                    _ => "FrameworkOrOther"
                } : "Host";
            properties.Add(new("Component", new ScalarValue(category)));
            var eventKind = source.Properties.TryGetValue("EventKind", out var requestedKind) && requestedKind is ScalarValue { Value: string safeKind }
                ? safeKind switch
                {
                    "ZohoPollStarted" or "ZohoPollCompleted" or "ZohoPollFailed" or "ZohoInboundRowFailed" or "ConversationProcessingStarted" or "ConversationProcessingSkipped" or "ConversationProcessingFailed" or "ConversationAnalysisStarted" or "ConversationAnalysisFailed" => safeKind,
                    _ => kind
                } : kind;
            if (category is "ZohoConversationPoller" or "ZohoReplyRuntime")
            {
                properties.RemoveAll(x => x.Name == "EventKind");
                properties.Add(new("EventKind", new ScalarValue(eventKind)));
                foreach (var key in new[] { "CorrelationId", "FailureCode", "Operation", "Stage", "ThreadIdPresent", "MessageIdPresent", "FolderIdPresent", "ConversationIdPresent", "QuoteIdPresent", "ContentFetchResult", "PersistInboundResult", "ImageFetchResult", "ImagePersistResult" })
                    if (source.Properties.TryGetValue(key, out var value) && value is ScalarValue { Value: string or bool }) properties.Add(new(key, value));
                foreach (var key in new[] { "ProviderRows", "Replies", "Duplicates", "Inserted", "Errors", "ElapsedMs", "PageCount" })
                    if (source.Properties.TryGetValue(key, out var value) && value is ScalarValue { Value: int or long }) properties.Add(new(key, value));
            }
            if (zohoOnly && eventKind is not ("ZohoPollFailed" or "ZohoInboundRowFailed")) return;
            // Dedicated Zoho error sink gets only reviewed diagnostic fields; lifecycle sink stays separate.
            if (zohoOnly)
            {
                var allowed = new HashSet<string>(StringComparer.Ordinal)
                {
                    "EventKind", "Component", "CorrelationId", "FailureCode", "ExceptionType", "Operation", "Stage", "MessageIdPresent", "FolderIdPresent", "ConversationIdPresent", "QuoteIdPresent", "ProviderRows", "Replies",
                    "Duplicates", "Inserted", "Errors", "ElapsedMs", "PageCount", "ThreadIdPresent", "ContentFetchResult", "PersistInboundResult", "ImageFetchResult", "ImagePersistResult"
                };
                properties.RemoveAll(property => !allowed.Contains(property.Name));
            }
            if (appErrorOnly)
            {
                var allowed = new HashSet<string>(StringComparer.Ordinal)
                {
                    "EventKind", "Component", "Step", "CorrelationId", "FailureCode", "Operation", "Code",
                    "ElapsedMs", "ProviderRows", "Replies", "Duplicates", "Inserted", "Errors", "PageCount", "CorrelationId", "FatalCorrelationId", "AppliedMigrationCount", "AppVersion", "AssemblyName", "AssemblyPath", "AssemblySha256", "MigrationAssemblyName", "MigrationAssemblyVersion", "MigrationAssemblyPath", "MigrationAssemblySha256", "DbContextType", "Provider", "ProviderVersion", "Environment", "MigrationCount", "MigrationNames", "ModelFingerprint", "ExceptionType", "ExceptionHResult", "ExceptionCategory", "ConfiguredOptIn", "FatalTerminationReason",
                    "ThreadIdPresent", "MessageIdPresent", "FolderIdPresent", "ConversationIdPresent", "QuoteIdPresent"
                };
                properties.RemoveAll(property => !allowed.Contains(property.Name));
            }
            // Never forward exceptions. Their type, message and stack can disclose provider data or paths.
            output.Emit(new LogEvent(source.Timestamp, source.Level, null, zohoOnly || appErrorOnly ? EmptyTemplate : Template, properties));
        }


    }

    private sealed class AllowlistJsonFormatter : ITextFormatter
    {
        public void Format(LogEvent logEvent, TextWriter output)
        {
            var json = new Dictionary<string, object?> { ["Timestamp"] = logEvent.Timestamp, ["Level"] = logEvent.Level.ToString() };
            foreach (var (name, value) in logEvent.Properties) json[name] = ToJsonValue(value);
            output.Write(JsonSerializer.Serialize(json));
            output.WriteLine();
        }
        private static object? ToJsonValue(LogEventPropertyValue value) => value switch
        {
            ScalarValue scalar => scalar.Value,
            SequenceValue sequence => sequence.Elements.Select(ToJsonValue).ToArray(),
            _ => null
        };
    }
}
