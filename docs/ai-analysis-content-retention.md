# AI analysis content retention

`AiAnalysis.AnalyzedContent` stores only current inbound message `Body` sent to analysis, bounded to 4096 characters. It is nullable so rows created before this migration remain null. It does not store provider payloads, credentials, headers, URLs, or the full conversation thread. Role/message context remains in prompt input and is not duplicated here.

Retention follows `AiAnalysis` row retention. Content must not be copied into Serilog, sanitized telemetry projections, exceptions, chat, or UI. Field exists for prompt-accuracy inspection and should not be exposed elsewhere without explicit requirement.
