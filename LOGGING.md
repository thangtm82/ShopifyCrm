# Safe diagnostic logging

Serilog routes existing `ILogger<T>` events and host startup/fatal/shutdown events to console JSON and JSON-lines files. Configuration deliberately lives in `Services/SafeLogging.cs`, not arbitrary `Serilog` config, so configuration cannot accidentally add an unsanitized sink. Existing appsettings logging sections are preserved. Serilog minimum level is Information; ASP.NET Core, HttpClient and EF Core are Warning. No request logging middleware, SQL detail or EF sensitive-data logging is enabled.

## Location / deployment

Files: `Path.Combine(AppContext.BaseDirectory, "Logs", "shopifycrm-.jsonl")` and app errors at `Path.Combine(AppContext.BaseDirectory, "Logs", "shopifycrm-errors-.jsonl")`. Zoho failures retain dedicated `Path.Combine(AppContext.BaseDirectory, "Logs", "zoho-errors-.jsonl")`.
For normal build: `bin/<Configuration>/net9.0/Logs/shopifycrm-YYYYMMDD.jsonl`.
For published deployment: `<publish-directory>/Logs/shopifycrm-YYYYMMDD.jsonl`.
This is outside `wwwroot`; do not expose it through static-file mappings. Service identity needs directory create/write/delete permission for rolling retention. Restrict read access to operators. Console output needs the same access controls. Read-only deployment directories require an approved code/path change before deployment. No fallback to a public directory.

Daily rolling plus 10 MiB size rolling; retain at most 14 files **total**, not 14 days, for each sink. Busiest days can consume several retained files. File sinks write unbuffered; shutdown closes and flushes all sinks. App error sink receives Error/Fatal plus explicitly classified Zoho failure events; Zoho sink remains Zoho-specific. A single event can exceed size threshold slightly. Disk/permission failures can still prevent file delivery; console remains useful. Do not enable Serilog SelfLog to an unreviewed sink: sink I/O exception text is not covered by this event boundary.

## Privacy boundary / deliberate omissions

Every event is rebuilt before console/file sinks. Original template, rendered text, arbitrary properties/scopes and raw exception object are discarded. Error JSON contains only `Timestamp`, `Level`, `EventKind`, `Component`, `CorrelationId`, `FailureCode`, `Operation` and bounded counters. It contains no `Message`, `MessageTemplate`, `Exception`, `Exception.Message`, `StackTrace`, `Type`, `HResult`, file/line, `ThreadIdCount`, request/provider payload, email, URL, token, credential, secret, connection string or SQL. Unknown templates become Unclassified. Direct Console/Debug/Trace writes bypass this boundary and are prohibited in repository application C# source.

Exceptions are used only to classify reviewed failure events. No exception metadata is serialized. `AllowlistJsonFormatter` writes error sinks directly from projected properties, preventing Serilog reserved message/template fields from entering error JSON.

Processor failures are captured before failure persistence; persistence failures are separately captured and rethrown. Existing workflow/state/retry/cancellation behavior is retained. Clarification email, worker, manual/global and Shopify conversion catches now supply exceptions to this same safe boundary. No historical stack can be reconstructed. Job 61 root cause remains unproven; this change makes future failures diagnosable, not fixed.

Offline regression: workspace `tmp/shopify-serilog-20261107/regression`; run `dotnet run --project Regression.csproj --no-restore --configuration Release` after local-cache restore. It never starts ShopifyCrm or connects to DB/providers. Production application was not started during implementation.
