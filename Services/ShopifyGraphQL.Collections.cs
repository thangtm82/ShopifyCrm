using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShopifyCrm.Services;

public sealed partial class ShopifyGraphQL
{
    public sealed record CollectionTarget(string Id, string Title, bool Smart);
    public sealed record CollectionCheck(bool Confirmed, IReadOnlyList<Error> Errors);
    private static readonly CollectionTarget[] RequiredCollectionTargets =
    [
        new("gid://shopify/Collection/692399243424", "Custom Business Logo Neon Signs", false)
    ];
    private static bool ValidCollectionId(string? id) => id != null && Regex.IsMatch(id, @"\Agid://shopify/Collection/[1-9][0-9]*\z");
    public static bool ValidCollectionTargets(IReadOnlyList<CollectionTarget>? targets) => targets is { Count: 1 } &&
        targets.SequenceEqual(RequiredCollectionTargets) &&
        targets.All(x => ValidCollectionId(x.Id));

    private async Task<CollectionTarget[]> ResolveCollectionsAsync(string token, CancellationToken ct)
    {
        const string stage = "collections";
        const string query = "query RequiredCollections($id0: ID!) { c0: collection(id: $id0) { id title ruleSet { appliedDisjunctively } } }";
        using var json = await PublicationRequestAsync(token, query, new { id0 = RequiredCollectionTargets[0].Id }, stage, ct);
        var data = json.RootElement.GetProperty("data");
        var resolved = new CollectionTarget[RequiredCollectionTargets.Length];
        for (var i = 0; i < resolved.Length; i++)
        {
            var node = data.GetProperty("c" + i);
            if (!TryString(node, "id", out var id) || id != RequiredCollectionTargets[i].Id || !TryString(node, "title", out var title) || title != RequiredCollectionTargets[i].Title)
                throw new ShopifyFailure("collection_missing", stage);
            var rules = node.GetProperty("ruleSet");
            if (rules.ValueKind is not (JsonValueKind.Null or JsonValueKind.Object)) throw new ShopifyFailure("invalid_response", stage);
            if (rules.ValueKind == JsonValueKind.Object && rules.GetProperty("appliedDisjunctively").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new ShopifyFailure("invalid_response", stage);
            resolved[i] = new(id, title, rules.ValueKind == JsonValueKind.Object);
        }
        return resolved;
    }

    // Called only in next durable processor phase, after saving returned product ID.
    // hasProduct checks exactly two resolved IDs; smart indexing delays quarantine, never recreate.
    public async Task<CollectionCheck> ConfirmCollectionsAsync(Product product, IReadOnlyList<CollectionTarget>? targets, CancellationToken ct = default)
    {
        if (!ValidProductId(product.Id) || product.Status != "ACTIVE" || !ValidCollectionTargets(targets))
            return new(false, [new("collection_targets_missing_or_invalid", "collectionMembership")]);
        var stage = "token";
        try
        {
            var token = await GetTokenAsync(ct);
            stage = "collectionMembership";
            const string query = "query ConfirmCollections($productId: ID!, $id0: ID!) { c0: collection(id: $id0) { id title hasProduct(id: $productId) } }";
            using var json = await PublicationRequestAsync(token, query, new { productId = product.Id, id0 = targets![0].Id }, stage, ct);
            var data = json.RootElement.GetProperty("data");
            for (var i = 0; i < 1; i++)
            {
                var collection = data.GetProperty("c" + i);
                if (!TryString(collection, "id", out var id) || id != targets[i].Id || !TryString(collection, "title", out var title) || title != targets[i].Title ||
                    collection.GetProperty("hasProduct").ValueKind != JsonValueKind.True)
                    return new(false, [new("collection_membership_needs_review", stage)]);
            }
            return new(true, []);
        }
        catch (ShopifyFailure e) when (LogFailure(e, e.Stage, product.Id)) { return new(false, [new(e.Code, e.Stage, e.Status)]); }
        catch (OperationCanceledException e) when (LogFailure(e, stage, product.Id)) { return new(false, [new("cancelled_or_timeout", stage)]); }
        catch (HttpRequestException e) when (LogFailure(e, stage, product.Id)) { return new(false, [new("transport_error", stage)]); }
        catch (Exception e) when ((e is JsonException or InvalidOperationException or KeyNotFoundException) && LogFailure(e, stage, product.Id)) { return new(false, [new("invalid_response", stage)]); }
    }
}
