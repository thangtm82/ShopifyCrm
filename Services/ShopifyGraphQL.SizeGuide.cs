using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShopifyCrm.Services;

public sealed partial class ShopifyGraphQL
{
    public sealed record SizeGuideUpload(string FileId, string Url);

    public static string SizeGuideFileName(string productId)
    {
        if (!Regex.IsMatch(productId, @"\Agid://shopify/Product/[1-9][0-9]*\z"))
            throw new InvalidDataException("Invalid Shopify product ID.");
        return productId["gid://shopify/Product/".Length..] + ".png";
    }

    // Standalone Files asset, never attached to product media or metafields.
    public async Task<SizeGuideUpload> UploadSizeGuideAsync(string productId, byte[] png, CancellationToken ct)
    {
        var filename = SizeGuideFileName(productId);
        MockupPolicy.RequireArtifact(png, "size-guide-upload");
        var token = await GetTokenAsync(ct);
        async Task<JsonElement> Query(string query, object variables)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _graphqlUrl)
            {
                Content = JsonContent.Create(new { query, variables })
            };
            request.Headers.Add("X-Shopify-Access-Token", token);
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) throw new InvalidDataException("Size guide Shopify HTTP error.");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (json.RootElement.TryGetProperty("errors", out var errors) &&
                errors.ValueKind != JsonValueKind.Null && errors.GetArrayLength() != 0)
                throw new InvalidDataException("Size guide GraphQL error.");
            return json.RootElement.GetProperty("data").Clone();
        }
        static void CheckErrors(JsonElement payload)
        {
            if (payload.GetProperty("userErrors").GetArrayLength() != 0)
                throw new InvalidDataException("Size guide Shopify user error.");
        }
        var stage = (await Query(StageMutation, new { input = new[] {
            new { filename, mimeType = "image/png", resource = "IMAGE", httpMethod = "PUT" }
        } })).GetProperty("stagedUploadsCreate");
        CheckErrors(stage);
        var targets = stage.GetProperty("stagedTargets");
        if (targets.GetArrayLength() != 1) throw new InvalidDataException("Invalid size guide staging target.");
        var target = targets[0];
        var url = target.GetProperty("url").GetString()!;
        var resource = target.GetProperty("resourceUrl").GetString()!;
        var parameters = target.GetProperty("parameters");
        ValidateStagingTarget(url, resource: false);
        ValidateStagingTarget(resource, resource: true);
        ValidatePutParameters(parameters, png.LongLength);
        using (var bytes = new ByteArrayContent(png))
        using (var upload = new HttpRequestMessage(HttpMethod.Put, url) { Content = bytes })
        {
            bytes.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            bytes.Headers.ContentLength = png.LongLength;
            foreach (var parameter in parameters.EnumerateArray())
            {
                var name = parameter.GetProperty("name").GetString()!;
                var value = parameter.GetProperty("value").GetString()!;
                if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    bytes.Headers.Remove(name);
                    bytes.Headers.Add(name, value);
                }
                else if (!name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    upload.Headers.Add(name, value);
            }
            using var response = await _http.SendAsync(upload, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw new InvalidDataException("Size guide staging upload failed.");
        }
        var created = (await Query(
            "mutation SizeGuide($files: [FileCreateInput!]!) { fileCreate(files: $files) { files { id fileStatus } userErrors { field message } } }",
            new { files = new[] { new { filename, originalSource = resource, contentType = "IMAGE", duplicateResolutionMode = "REPLACE" } } }))
            .GetProperty("fileCreate");
        CheckErrors(created);
        var files = created.GetProperty("files");
        if (files.GetArrayLength() != 1) throw new InvalidDataException("Invalid size guide file response.");
        var id = files[0].GetProperty("id").GetString()!;
        if (!Regex.IsMatch(id, @"\Agid://shopify/MediaImage/[1-9][0-9]*\z"))
            throw new InvalidDataException("Invalid size guide file ID.");
        for (var i = 0; i < 20; i++)
        {
            var node = (await Query("query SizeGuideStatus($id: ID!) { node(id: $id) { ... on MediaImage { id fileStatus image { url } } } }", new { id })).GetProperty("node");
            var status = node.GetProperty("fileStatus").GetString();
            if (status == "FAILED") throw new InvalidDataException("Size guide processing failed.");
            if (status == "READY")
            {
                var imageUrl = node.GetProperty("image").GetProperty("url").GetString()!;
                if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                    !string.Equals(Uri.UnescapeDataString(uri.Segments.Last()), filename, StringComparison.Ordinal))
                    throw new InvalidDataException("Size guide filename mismatch.");
                return new(id, imageUrl);
            }
            if (i < 19) await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
        throw new InvalidDataException("Size guide processing timed out.");
    }
}
