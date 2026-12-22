using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ImageMagick;
using ShopifyCrm.Services;

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
}

static async Task RejectAsync<T>(Func<Task> action, string name) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected rejection: " + name);
}

using var image = new MagickImage(MagickColors.Blue, 64, 64);
var png = image.ToByteArray(MagickFormat.Png);
var prompt = "Tạo hình ảnh neon sign từ bức ảnh";
var options = new QuoteImageOptions
{
    Provider = "openai-edits",
    Edits = new() { Endpoint = "http://localhost:3000/v1/images/edits", Model = "gpt-image-2.6", ApiKey = "test-only-token" }
};
options.Validate();

var body = JsonSerializer.Serialize(new
{
    created = 1797932855,
    data = new[] { new { b64_json = Convert.ToBase64String(png), revised_prompt = prompt } },
    usage = new { total_tokens = 1892 }
});
var handler = new FakeEditsHandler(async (request, ct) =>
{
    Check(request.Method == HttpMethod.Post && request.RequestUri!.AbsoluteUri == options.Edits.Endpoint, "POST configured endpoint");
    Check(request.Headers.Authorization?.Scheme == "Bearer" && request.Headers.Authorization.Parameter == options.Edits.ApiKey, "separate bearer token");
    Check(request.Content is MultipartFormDataContent, "multipart body");
    var parts = ((MultipartFormDataContent)request.Content!).ToDictionary(p => p.Headers.ContentDisposition!.Name!.Trim('"'));
    Check(parts.Count == 3, "exact request fields");
    Check(await parts["model"].ReadAsStringAsync(ct) == options.Edits.Model, "model field");
    Check(await parts["prompt"].ReadAsStringAsync(ct) == prompt, "prompt field");
    Check(parts["image"].Headers.ContentDisposition!.FileName!.Trim('"') == "reference.png", "safe file name");
    Check(parts["image"].Headers.ContentType!.MediaType == "image/png", "PNG MIME");
    Check((await parts["image"].ReadAsByteArrayAsync(ct)).SequenceEqual(png), "exact source PNG");
    return JsonResponse(body);
});
using var http = new HttpClient(handler);
var edits = new OpenAIImageEditsClient(http, options);
var chatCalls = 0;
var oldCalls = 0;
var router = new ProductionQuoteImage(
    (b, p, c) => { chatCalls++; return Task.FromResult(b); },
    (b, p, c) => { oldCalls++; return Task.FromResult(b); },
    options, edits.GenerateAsync);
Check((await router.GenerateAsync(png, prompt, default)).SequenceEqual(png), "decoded PNG");
Check(handler.Calls == 1 && chatCalls == 0 && oldCalls == 0, "new provider only");
options.Provider = "openai";
await router.GenerateAsync(png, prompt, default);
options.Provider = "chatgpt";
await router.GenerateAsync(png, prompt, default);
Check(handler.Calls == 1 && oldCalls == 1 && chatCalls == 1, "both existing providers preserved");
options.Provider = "openai-edits";

var fail = new FakeEditsHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)));
using var failHttp = new HttpClient(fail);
var fails = new OpenAIImageEditsClient(failHttp, options);
var failRouter = new ProductionQuoteImage(
    (_, _, _) => throw new InvalidOperationException("unexpected fallback"),
    (_, _, _) => throw new InvalidOperationException("unexpected fallback"),
    options, fails.GenerateAsync);
try { await failRouter.GenerateAsync(png, prompt, default); throw new InvalidOperationException("Expected 502"); }
catch (HttpRequestException ex) { Check(ex.StatusCode == HttpStatusCode.BadGateway, "preserve HTTP status"); }
Check(fail.Calls == 1, "no retry or fallback on 502");

foreach (var invalid in new[] {
    "{", "{\"data\":[]}", "{\"data\":[{\"b64_json\":\"\"}]}",
    "{\"data\":[{\"b64_json\":\"not-base64!\"}]}", "{\"data\":[{\"url\":\"https://example.invalid/image.png\"}]}"
})
{
    using var invalidHttp = new HttpClient(new FakeEditsHandler((_, _) => Task.FromResult(JsonResponse(invalid))));
    var invalidClient = new OpenAIImageEditsClient(invalidHttp, options);
    await RejectAsync<InvalidDataException>(() => invalidClient.GenerateAsync(png, prompt), "malformed provider response");
}
using (var wrongHttp = new HttpClient(new FakeEditsHandler((_, _) => Task.FromResult(JsonResponse("{\"data\":[{\"b64_json\":\"AQIDBA==\"}]}")))))
{
    var wrong = new OpenAIImageEditsClient(wrongHttp, options);
    await RejectAsync<MockupDiagnosticException>(() => wrong.GenerateAsync(png, prompt), "non-PNG output");
}
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    await RejectAsync<OperationCanceledException>(() => edits.GenerateAsync(png, prompt, cancelled.Token), "cancelled before payment");
    Check(handler.Calls == 1, "cancelled request never sent");
}
options.Edits.ApiKey = "";
await RejectAsync<InvalidOperationException>(() => router.GenerateAsync(png, prompt, default), "missing edits API key");
options.Provider = "openai";
options.Validate(); // unrelated edits options must not block existing deployment
Console.WriteLine("Image edits contract and routing checks passed.");

static HttpResponseMessage JsonResponse(string json)
    => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

sealed class FakeEditsHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle) : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        return handle(request, ct);
    }
}
