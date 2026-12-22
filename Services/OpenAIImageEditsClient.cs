using System.Net.Http.Headers;
using System.Text.Json;

namespace ShopifyCrm.Services;

// This provider uses the supplied multipart image-edits contract, not the existing
// JSON/binary image-generations contract or the planning/verification API.
public sealed class OpenAIImageEditsClient(HttpClient client, QuoteImageOptions options)
{
    private const int MaxBase64Length = ((SourceConverter.MaxInputBytes + 2) / 3) * 4;
    private const int MaxResponseBytes = MaxBase64Length + 1024 * 1024;
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(10);

    public async Task<byte[]> GenerateAsync(byte[] source, string prompt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        ct.ThrowIfCancellationRequested();
        var settings = options.Edits ?? throw new InvalidOperationException("QuoteImage:Edits is required.");
        var endpoint = settings.Validate();
        MockupPolicy.RequireArtifact(source, "generation-reference");

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(settings.Model), "model");
        multipart.Add(new StringContent(prompt), "prompt");
        var image = new ByteArrayContent(source);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        multipart.Add(image, "image", "reference.png");
        request.Content = multipart;

        // One request only. A 502/timeout can occur after a paid operation has started.
        // Bound the whole request (including streaming the response), not just its headers.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(RequestTimeout);
        var token = deadline.Token;
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"OpenAI image edits request failed with HTTP {(int)response.StatusCode}.", null, response.StatusCode);

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType != null && !mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) &&
            !mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Image edits response was not JSON.");
        if (response.Content.Headers.ContentLength > MaxResponseBytes)
            throw new MockupDiagnosticException("generation-output", "artifact", "byte_limit");

        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) != 0)
        {
            if (buffer.Length + count > MaxResponseBytes)
                throw new MockupDiagnosticException("generation-output", "artifact", "byte_limit");
            buffer.Write(chunk, 0, count);
        }

        byte[] png;
        try
        {
            using var doc = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, checked((int)buffer.Length)));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array ||
                data.GetArrayLength() != 1 || data[0].ValueKind != JsonValueKind.Object ||
                !data[0].TryGetProperty("b64_json", out var b64) || b64.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Image edits response must contain exactly one base64 image.");
            var encoded = b64.GetString();
            if (string.IsNullOrWhiteSpace(encoded))
                throw new InvalidDataException("Image edits response has no image.");
            if (encoded.Length > MaxBase64Length)
                throw new MockupDiagnosticException("generation-output", "artifact", "byte_limit");
            png = Convert.FromBase64String(encoded);
        }
        catch (JsonException) { throw new InvalidDataException("Image edits response contains invalid JSON."); }
        catch (FormatException) { throw new InvalidDataException("Image edits response contains invalid base64."); }

        token.ThrowIfCancellationRequested();
        // Keep the same PNG artifact validation and bytes as the existing mockup flow.
        MockupPolicy.RequireArtifact(png, "generation-output");
        return png;
    }
}

public sealed class OpenAIImageEditsOptions
{
    public string Endpoint { get; set; } = "http://localhost:3000/v1/images/edits";
    public string Model { get; set; } = "gpt-image-2.6";
    public string ApiKey { get; set; } = "";

    public Uri Validate()
    {
        // The loopback sample is supported over HTTP. Remote endpoints must use TLS.
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ||
            string.IsNullOrWhiteSpace(uri.Host) || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("QuoteImage:Edits:Endpoint must be an absolute HTTPS URL or a loopback HTTP URL without credentials, query or fragment.");
        if (string.IsNullOrWhiteSpace(Model) || Model.Any(char.IsControl))
            throw new InvalidOperationException("QuoteImage:Edits:Model is required.");
        if (string.IsNullOrWhiteSpace(ApiKey) || ApiKey.Any(char.IsWhiteSpace) || ApiKey.Any(char.IsControl))
            throw new InvalidOperationException("QuoteImage:Edits:ApiKey is required and must not contain whitespace or control characters.");
        return uri;
    }
}
