# Restricted raw exception logging

Raw exception sink defaults OFF. `appsettings.json` explicitly sets `Diagnostics:RawExceptionOptIn=true` for this deployment. ASP.NET Core configuration precedence remains active: environment variable `Diagnostics__RawExceptionOptIn=false` overrides JSON and disables sink; `Diagnostics__RawExceptionLogPath` overrides restricted file path. Legacy `SHOPIFYCRM_RAW_EXCEPTION_OPT_IN` and `SHOPIFYCRM_RAW_EXCEPTION_LOG_PATH` remain supported as explicit overrides for compatibility. Serilog writes events carrying `Exception` to dedicated restricted sink.

Normal `shopifycrm-*.jsonl`, console output, app-error sink, Zoho sink, persisted telemetry, and UI remain bounded by `SafeLogging`; raw exception object does not pass through those sinks. Raw file uses Serilog JSON and preserves exception type, message, stack, and inner exceptions.

Raw logs can contain secrets, PII, provider payloads, and local paths. Restrict filesystem access, encrypt at rest where required, apply short retention, and never expose file contents through UI or telemetry. Review access and retention under production security policy.

Verification:

```text
dotnet build ShopifyCrm.csproj --no-restore
# after publish artifact exists:
dotnet run --project harness/ZohoOAuthHarness.csproj -p:PublishArtifact=<publish-directory> -p:PUBLISH_ARTIFACT=<publish-directory>
```

Harness asserts raw sink output contains exception type, messages, stack, and inner exception; safe sink excludes raw details. Harness exits nonzero on failure.
