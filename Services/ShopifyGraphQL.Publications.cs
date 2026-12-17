using System.Net.Http.Json;
using System.Text.Json;

namespace ShopifyCrm.Services;

public sealed partial class ShopifyGraphQL
{
    public sealed record Publication(string Id, string Name, bool Published);
    public sealed record PublicationResult(Publication? Publication, IReadOnlyList<Error> Errors)
    {
        public bool IsSuccess => Publication is { Name: "Online Store", Published: true } p && ValidPublicationId(p.Id) && Errors.Count == 0;
    }
    private static bool ValidPublicationId(string? id) => id != null && System.Text.RegularExpressions.Regex.IsMatch(id, @"\Agid://shopify/Publication/[1-9][0-9]*\z");
    // Deprecated app.title remains documented on Publication and works across older configured versions.
    // Exact title only, across ALL pages; never first-match, substring or inferred numeric app ID.
    private const string PublicationsQuery = "query OnlineStorePublications($after: String) { publications(first: 100, after: $after) { nodes { id app { title } } pageInfo { hasNextPage endCursor } } }";
    private const string PublishMutation = "mutation PublishOnlineStore($id: ID!, $publicationId: ID!) { publishablePublish(id: $id, input: [{publicationId: $publicationId}]) { publishable { ... on Product { id status } publishedOnPublication(publicationId: $publicationId) } userErrors { field message } } }";

    public async Task<PublicationResult> PublishOnlineStoreAsync(Product product, CancellationToken ct = default, Func<JobTimeline.Signal, Task>? progress = null,
        string? description = null, string? notes = null, string? copyContract = null)
    {
        if (description == null || notes == null || copyContract != SalesCopy.Version)
            throw new InvalidDataException("Validated sales description contract required.");
        MockupPolicy.ValidatePublicDescription(product.Title, description, notes);
        if (!ValidProductId(product.Id) || product.Status != "ACTIVE") throw new ArgumentException("Confirmed ACTIVE product required.", nameof(product));
        string stage = "token";
        string? publicationId = null;
        try
        {
            await JobTimeline.ReportAsync(progress, stage, "started");
            var token = await GetTokenAsync(ct);
            await JobTimeline.ReportAsync(progress, stage, "succeeded");
            stage = "publications";
            await JobTimeline.ReportAsync(progress, stage, "started");
            var matches = new HashSet<string>(StringComparer.Ordinal);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string? after = null;
            do
            {
                using var json = await PublicationRequestAsync(token, PublicationsQuery, new { after }, stage, ct);
                var connection = json.RootElement.GetProperty("data").GetProperty("publications");
                var nodes = connection.GetProperty("nodes");
                if (nodes.ValueKind != JsonValueKind.Array) throw new ShopifyFailure("invalid_response", stage);
                foreach (var node in nodes.EnumerateArray())
                {
                    if (!TryString(node, "id", out var id) || !ValidPublicationId(id) || !ids.Add(id) ||
                        !TryString(node.GetProperty("app"), "title", out var title)) throw new ShopifyFailure("invalid_response", stage);
                    if (title == "Online Store") matches.Add(id);
                }
                var page = connection.GetProperty("pageInfo");
                var next = page.GetProperty("hasNextPage").GetBoolean();
                if (!next) break;
                if (!TryString(page, "endCursor", out after) || !cursors.Add(after)) throw new ShopifyFailure("invalid_pagination", stage);
            } while (true);
            if (matches.Count != 1) throw new ShopifyFailure(matches.Count == 0 ? "online_store_missing" : "online_store_ambiguous", stage);
            publicationId = matches.Single();
            await JobTimeline.ReportAsync(progress, stage, "succeeded");
            stage = "publishablePublish";
            await JobTimeline.ReportAsync(progress, stage, "started");
            using var published = await PublicationRequestAsync(token, PublishMutation, new { id = product.Id, publicationId }, stage, ct);
            var payload = published.RootElement.GetProperty("data").GetProperty("publishablePublish");
            var errors = payload.GetProperty("userErrors");
            if (errors.ValueKind != JsonValueKind.Array) throw new ShopifyFailure("invalid_response", stage);
            if (errors.GetArrayLength() != 0) throw new ShopifyFailure("user_errors", stage);
            var resource = payload.GetProperty("publishable");
            if (!TryString(resource, "id", out var confirmedId) || confirmedId != product.Id ||
                !TryString(resource, "status", out var status) || status != "ACTIVE" ||
                resource.GetProperty("publishedOnPublication").ValueKind != JsonValueKind.True)
                throw new ShopifyFailure("publication_not_confirmed", stage);
            return new(new(publicationId, "Online Store", true), []);
        }
        catch (OperationCanceledException e) when (LogFailure(e, stage, product.Id)) { return Failed("cancelled_or_timeout"); }
        catch (ShopifyFailure e) when (LogFailure(e, e.Stage, product.Id)) { return new(publicationId == null ? null : new(publicationId, "Online Store", false), [new(e.Code, e.Stage, e.Status)]); }
        catch (HttpRequestException e) when (LogFailure(e, stage, product.Id)) { return Failed("transport_error"); }
        catch (Exception e) when ((e is JsonException or InvalidOperationException or KeyNotFoundException) && LogFailure(e, stage, product.Id)) { return Failed("invalid_response"); }
        PublicationResult Failed(string code) => new(publicationId == null ? null : new(publicationId, "Online Store", false), [new(code, stage)]);
    }

    private async Task<JsonDocument> PublicationRequestAsync(string token, string query, object variables, string stage, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _graphqlUrl) { Content = JsonContent.Create(new { query, variables }) };
        request.Headers.Add("X-Shopify-Access-Token", token);
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new ShopifyFailure("http_error", stage, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        try
        {
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ShopifyFailure("invalid_response", stage);
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind != JsonValueKind.Null &&
                (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() != 0)) throw new ShopifyFailure("graphql_errors", stage);
            return json;
        }
        catch { json.Dispose(); throw; }
    }
}
