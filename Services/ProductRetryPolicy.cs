namespace ShopifyCrm.Services;

public static class ProductRetryPolicy
{
    public const int MaxCreationAttempts = 3;

    public static bool IsTransient(ShopifyGraphQL.Error? error) => error is not null &&
        error.Stage is "token" or "collections" or "stagedUploadsCreate" or "upload" &&
        (error.Code == "transport_error" && error.HttpStatus == null ||
         error.Code == "http_error" && error.HttpStatus is { } status && (int)status is 408 or 429 or 500 or 502 or 503 or 504);

    public static bool SafeFailure(ShopifyGraphQL.UploadResult? outcome) => outcome is
        { ProvenPreCreateFailure: true, Result.Product: null, Result.Errors.Count: > 0, Images: not null } && outcome.Result.Errors.All(IsTransient);

    public static bool HasSelectedPair(MockupDocument doc) => QuoteWorkflow.AllImagesReady(doc) &&
        doc.Attempts is not null && doc.Product?.ImageKeys is { } keys && keys.Length == MockupPolicy.ImageCount &&
        keys.All(k => !string.IsNullOrWhiteSpace(k)) && keys.Distinct(StringComparer.Ordinal).Count() == keys.Length &&
        Enumerable.Range(1, keys.Length).All(i => doc.Attempts.Count(a => a != null && a.Image == i && a.Key == keys[i - 1] && MockupPolicy.Usable(a)) == 1);

    public static bool CanRetry(string state, MockupDocument doc)
    {
        var p = doc.Product;
        // Legacy outcomes lack pipeline provenance and full attempt history: keep review, never infer count=1.
        return state == "ProductNeedsReview" && HasSelectedPair(doc) && p is
            { State: "needsreview", Confirmed: null, Publication: null, PublicationAttemptedAt: null, AttemptedAt: not null,
              CreationAttempts.Count: > 0 and < MaxCreationAttempts, Errors.Count: > 0, Images: not null } &&
            p.CreationAttempts.All(a => a is not null && a.AttemptedAt != default && SafeFailure(a.Outcome)) &&
            p.CreationAttempts.Select(a => a.AttemptedAt).Distinct().Count() == p.CreationAttempts.Count &&
            p.CreationAttempts[^1].AttemptedAt == p.AttemptedAt &&
            p.Errors.SequenceEqual(p.CreationAttempts[^1].Outcome!.Result.Errors) &&
            p.Images.SequenceEqual(p.CreationAttempts[^1].Outcome!.Images);
    }
}
