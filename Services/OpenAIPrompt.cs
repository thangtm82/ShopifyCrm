using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShopifyCrm.Services
{
    public class OpenAIPrompt
    {
        private readonly HttpClient client;
        private readonly OpenAIOptions openAIOptions;

        public OpenAIPrompt(HttpClient client, OpenAIOptions openAIOptions)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(openAIOptions);
            this.client = client;
            this.openAIOptions = openAIOptions;
        }

        // One strict planning response supplies six content fields plus clarification/room metadata.
        // Ready has six nonblank fields; clarification has empty prompts and explicit Metadata.Status.
        public Task<MockupContent> GetPromptAsync(string prompt, string imageUrl, CancellationToken cancellationToken = default)
            => GetMockupContentAsync(prompt, imageUrl, cancellationToken);

        public async Task<MockupContent> GetMockupContentAsync(string prompt, string imageUrl, CancellationToken cancellationToken = default)
            => MockupPolicy.ParsePlan(await GetChatContentAsync(prompt, imageUrl, cancellationToken), validateDescription: false).Content();

        // Same native chat provider/model; text-only result, no replanning or image generation.
        public Task<string> RewriteDescriptionAsync(string prompt, string imageUrl, CancellationToken ct)
            => GetChatContentAsync(prompt, imageUrl, ct);

        public Task<string> ClassifyLogoAsync(string prompt, string imageUrl, CancellationToken ct)
            => GetChatContentAsync(prompt, imageUrl, ct);

        // Source selection belongs to the mockup pipeline, not reply intent analysis.
        public Task<string> SelectSourceAsync(string prompt, IReadOnlyList<string> imageUrls, CancellationToken ct)
        {
            if (imageUrls.Count is < 2 or > MockupPolicy.MaxSources)
                throw new ArgumentOutOfRangeException(nameof(imageUrls));
            return GetChatContentAsync(prompt, imageUrls, ct);
        }

        private Task<string> GetChatContentAsync(string prompt, string imageUrl, CancellationToken cancellationToken)
            => GetChatContentAsync(prompt, new[] { imageUrl }, cancellationToken);

        private async Task<string> GetChatContentAsync(string prompt, IReadOnlyList<string> imageUrls, CancellationToken cancellationToken)
        {
            var content = new List<object> { new { type = "text", text = prompt } };
            foreach (var imageUrl in imageUrls)
            {
                ValidateInput(prompt, imageUrl);
                content.Add(new { type = "image_url", image_url = new { url = imageUrl, detail = "high" } });
            }
            using var request = CreateRequest("v1/chat/completions", new
            {
                model = openAIOptions.Model,
                messages = new[] { new { role = "user", content = content.ToArray() } },
                stream = false
            });
            using var response = await client.SendAsync(request, cancellationToken);
            EnsureSuccess(response);
            try
            {
                using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                return ReadChatContent(document.RootElement, "planning-request");
            }
            catch (JsonException e)
            {
                throw MockupDiagnosticException.Json("planning-request", e);
            }
        }

        public async Task<byte[]> GenImageAsync(string prompt, string imageUrl, CancellationToken cancellationToken = default, string size = "auto")
        {
            //cx/gpt-6-sol-image
            ValidateInput(prompt, imageUrl);
            if (size != "auto" && size != "1024x1024") throw new ArgumentException("Unsupported image size.", nameof(size));
            using var request = CreateRequest("v1/images/generations?response_format=binary", new
            {
                model = "chatgpt-web/gpt-6.3-astra-image",
                //model = "cx/gpt-6.3-astra-image",//"cx /gpt-6-sol-image",//"cx/gpt-image-2.5",
                prompt,
                n = 1,
                size,
                quality = "high",
                background = "opaque",
                image_detail = "high",
                output_format = "png",
                image = imageUrl
            });
            using var response = await client.SendAsync(request, cancellationToken);
            EnsureSuccess(response);
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType != null && !mediaType.Equals("image/png", StringComparison.OrdinalIgnoreCase)
                && !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("OpenAI image response had an unexpected content type.");
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            // ponytail: signature only, NOT PNG integrity/dimensions/decoding; add decoder before claiming validated raster output.
            if (bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidOperationException("OpenAI image response did not contain a PNG signature.");
            return bytes;
        }

        public async Task<string> VerifyMockupAsync(string policy, string originalUrl, byte[] png, CancellationToken ct)
        {
            ValidateInput(policy, originalUrl);
            using var request = CreateRequest("v1/chat/completions", new
            {
                model = openAIOptions.Model,
                messages = new[] { new { role = "user", content = new object[] {
                    new { type = "text", text = policy },
                    new { type = "image_url", image_url = new { url = originalUrl, detail = "high" } },
                    new { type = "image_url", image_url = new { url = "data:image/png;base64," + Convert.ToBase64String(png), detail = "high" } }
                } } },
                stream = false
            });
            using var response = await client.SendAsync(request, ct);
            EnsureSuccess(response);
            try
            {
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                return ReadChatContent(document.RootElement, "verification-request");
            }
            catch (JsonException e) { throw MockupDiagnosticException.Json("verification-request", e); }
        }

        private static string ReadChatContent(JsonElement root, string step)
        {
            if (root.ValueKind != JsonValueKind.Object) throw new MockupDiagnosticException(step, "json", "expected_object");
            if (!root.TryGetProperty("choices", out var choices)) throw new MockupDiagnosticException(step, "choices", "missing_field");
            if (choices.ValueKind != JsonValueKind.Array) throw new MockupDiagnosticException(step, "choices", "expected_array");
            if (choices.GetArrayLength() == 0) throw new MockupDiagnosticException(step, "choices[0]", "missing_field");
            if (choices[0].ValueKind != JsonValueKind.Object) throw new MockupDiagnosticException(step, "choices[0]", "expected_object");
            if (!choices[0].TryGetProperty("message", out var message)) throw new MockupDiagnosticException(step, "message", "missing_field");
            if (message.ValueKind != JsonValueKind.Object) throw new MockupDiagnosticException(step, "message", "expected_object");
            if (!message.TryGetProperty("content", out var content)) throw new MockupDiagnosticException(step, "content", "missing_field");
            if (content.ValueKind != JsonValueKind.String) throw new MockupDiagnosticException(step, "content", "expected_string");
            if (string.IsNullOrWhiteSpace(content.GetString())) throw new MockupDiagnosticException(step, "content", "required_nonblank");
            return content.GetString()!;
        }

        private HttpRequestMessage CreateRequest<T>(string path, T body)
        {
            if (!Uri.TryCreate(openAIOptions.BaseUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException("OpenAI:BaseUrl must be an absolute HTTP(S) URL without credentials, query or fragment.");
            if (string.IsNullOrWhiteSpace(openAIOptions.ApiKey) || openAIOptions.ApiKey.Any(char.IsWhiteSpace)
                || openAIOptions.ApiKey.Any(char.IsControl))
                throw new ArgumentException("OpenAI:ApiKey must be configured as a nonempty token without whitespace or control characters.");
            if (string.IsNullOrWhiteSpace(openAIOptions.Model))
                throw new ArgumentException("OpenAI:Model must be configured as a nonempty model identifier.");
            var baseUri = new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
            var authorization = new AuthenticationHeaderValue("Bearer", openAIOptions.ApiKey);
            var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, path));
            request.Headers.Authorization = authorization;
            request.Content = JsonContent.Create(body);
            return request;
        }

        private static void EnsureSuccess(HttpResponseMessage response)
        {
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"OpenAI request failed with HTTP {(int)response.StatusCode}.", null, response.StatusCode);
        }

        private static void ValidateInput(string prompt, string imageUrl)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
            if (imageUrl.StartsWith("data:image/png;base64,", StringComparison.Ordinal))
            {
                if (imageUrl.Length > 40 * 1024 * 1024) throw new ArgumentException("Source image too large.");
                return;
            }
            if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || !string.IsNullOrEmpty(uri.UserInfo))
                throw new ArgumentException("Image URL must be an absolute HTTP(S) URL without credentials.", nameof(imageUrl));
        }
    }

    public sealed class OpenAIOptions
    {
        public string BaseUrl { get; set; } = "https://web.signcustomiser.com";
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "";
    }
}
