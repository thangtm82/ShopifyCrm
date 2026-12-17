# Customer Services clarification email

`QuoteMockupProcessor` keeps its clarification warning, commits `Clarification`, actual question and Pending delivery marker together, then sends a plain-text email to the configured Customer Services mailbox only. No original customer address, CC/BCC or fallback. Quote and job database IDs appear in subject/body. No links are invented.

No existing email transport/outbox was present. Built-in `System.Net.Mail.SmtpClient` uses authenticated SMTP with mandatory STARTTLS. No package added. Existing jsonb job document plus revision compare-and-swap stores delivery state, so no migration is needed.

## Required configuration

Configure these via normal ASP.NET configuration (environment variables use `__` instead of `:`), or development user secrets. Do not commit credentials:

- `ClarificationEmail:CustomerServicesEmail`: actual Customer Services bare mailbox, required; no default.
- `ClarificationEmail:From`: authorized sender bare mailbox, required.
- `ClarificationEmail:Host`: SMTP host, required.
- `ClarificationEmail:Port`: STARTTLS SMTP port, default 587.
- `ClarificationEmail:Username`: required.
- `ClarificationEmail:Password`: required.

Existing configuration files were not changed. Inspection found no configured CS recipient or SMTP transport. Feature is NOT live configured until these values are supplied. Missing/invalid configuration logs a full exception with quote/job IDs; clarification remains durable and Pending. Configuration reload requires normal service restart because options follow existing singleton binding convention.

## Gmail configuration

Gmail supports this STARTTLS sender with an app password (Google account 2-Step Verification and app-password eligibility required). Set through deployment environment or development user secrets, not chat or committed files:

```text
ClarificationEmail__Host=smtp.gmail.com
ClarificationEmail__Port=587
ClarificationEmail__Username=<authorized Gmail account>
ClarificationEmail__From=<same authorized Gmail mailbox>
ClarificationEmail__Password=<Google app password stored securely>
ClarificationEmail__CustomerServicesEmail=<actual Customer Services mailbox>
```

Do not send passwords in chat. No address is inferred from customer data. No config values were populated during development.

## Delivery and recovery

- `clarificationEmail.state = Pending`: saved with plan. Worker checks clarification jobs at each mockup-processing round, before AI/product work. Legacy Clarification jobs without an explicit Pending marker are never emailed. Recovery filters jsonb Pending markers before ordering/limiting to 40 jobs per round; historical/Sent/InFlight jobs cannot starve Pending work. First worker startup round still skips all mockup work, preserving existing policy.
- `InFlight`: revision CAS is committed before SMTP. Concurrent worker/manual calls lose CAS and do not send. No automatic reclaim or timeout.
- `Sent`: SMTP accepted message, then durable acknowledgement saved. Routine repeats skip it.
- SMTP errors, cancellation after claim, crash, or acknowledgement DB failure leave InFlight. Clarification state/question never changes; paid planning never replays. Full exception and safe quote/job IDs are logged. SMTP has no idempotency guarantee, so uncertain outcomes MUST NOT automatically resend.

Operator recovery: inspect quote/job document and SMTP/provider logs. Confirm delivery before marking Sent; reset only delivery marker to Pending after proving message was not accepted, using revision-checked DB maintenance. Do not reset job state or rerun planning. No reset endpoint or automatic retry of ambiguous sends is provided.

Pending scan follows existing worker architecture: automatic delivery/recovery requires QuoteSync enabled and valid sync configuration. Fresh manual planning dispatches immediately after commit even without worker. Existing manual UI prevents restarting Clarification jobs.

## Offline validation

Runnable console checks and originals/diff reside outside repository at `C:\Users\PC\.openclaw\workspace\artifacts\shopify-clarification-email`.

Build: `dotnet build --no-restore`

Checks: `dotnet run --no-restore --project C:\Users\PC\.openclaw\workspace\artifacts\shopify-clarification-email\checks\Checks.csproj`

Checks exercise mailbox validation, plain-text content, legacy JSON, durable state roundtrips, and source invariants for save-before-send, CAS-before-send and non-replay. No external sends or DB/API calls. Database concurrency/SMTP integration was not run against live systems.
