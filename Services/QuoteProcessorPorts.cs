using Microsoft.Extensions.DependencyInjection;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public interface IQuoteProcessorRuntime
{
    Task<bool> StepAsync(CrmDbContext db, long quoteId, CancellationToken ct);
}

// Network boundaries stay replaceable in runtime harnesses; ProcessJobAsync remains production path.
public interface IQuoteSourcePort { Task<byte[]> DownloadAsync(string url, CancellationToken ct); }
public interface IQuoteAiPort
{
    Task<string> ClassifyLogoAsync(string prompt, string imageUrl, CancellationToken ct) => RewriteAsync(prompt, imageUrl, ct);
    Task<string> SelectSourceAsync(string prompt, IReadOnlyList<string> imageUrls, CancellationToken ct) => throw new NotSupportedException("Multi-image source selection is not implemented by this port.");
    Task<MockupContent> PlanAsync(string prompt, string imageUrl, CancellationToken ct);
    Task<string> RewriteAsync(string prompt, string imageUrl, CancellationToken ct);
    Task<string> VerifyAsync(string policy, string originalUrl, byte[] png, CancellationToken ct);
}
public interface IQuoteImagePort { Task<byte[]> GenerateAsync(byte[] source, string prompt, CancellationToken ct); }
public interface IQuoteShopifyPort
{
    Task<ShopifyGraphQL.UploadResult> CreateAsync(string title, string description, IReadOnlyList<ShopifyGraphQL.Image> images, CancellationToken ct, string email, Func<JobTimeline.Signal, Task> progress, string notes, string? copyContract);
    Task<ShopifyGraphQL.UploadResult> CreateAsync(string title, string description, IReadOnlyList<ShopifyGraphQL.Image> images, CancellationToken ct, string email, Func<JobTimeline.Signal, Task> progress, string notes, string? copyContract, string? logoType) => logoType is null or "custom" ? CreateAsync(title, description, images, ct, email, progress, notes, copyContract) : throw new NotSupportedException("Text pricing requires a pricing-aware Shopify port.");
    Task<ShopifyGraphQL.PublicationResult> PublishAsync(ShopifyGraphQL.Product product, CancellationToken ct, Func<JobTimeline.Signal, Task> progress, string description, string notes, string? copyContract);
    Task<ShopifyGraphQL.SizeGuideUpload> UploadSizeGuideAsync(string id, byte[] png, CancellationToken ct) => throw new NotSupportedException();
}
public sealed class ProductionQuoteShopify(Func<ShopifyGraphQL> factory) : IQuoteShopifyPort
{
    public Task<ShopifyGraphQL.UploadResult> CreateAsync(string t,string d,IReadOnlyList<ShopifyGraphQL.Image> i,CancellationToken c,string e,Func<JobTimeline.Signal,Task> p,string n,string? x) => factory().CreateFromPngAsync(t,d,i,c,e,p,n,x);
    public Task<ShopifyGraphQL.UploadResult> CreateAsync(string t,string d,IReadOnlyList<ShopifyGraphQL.Image> i,CancellationToken c,string e,Func<JobTimeline.Signal,Task> p,string n,string? x,string? logoType) => factory().CreateFromPngAsync(t,d,i,c,e,p,n,x,logoType);
    public Task<ShopifyGraphQL.PublicationResult> PublishAsync(ShopifyGraphQL.Product p,CancellationToken c,Func<JobTimeline.Signal,Task> x,string d,string n,string? q) => factory().PublishOnlineStoreAsync(p,c,x,d,n,q);
    public Task<ShopifyGraphQL.SizeGuideUpload> UploadSizeGuideAsync(string id, byte[] png, CancellationToken ct) => factory().UploadSizeGuideAsync(id, png, ct);
}

public interface IQuoteMailPort
{
    string ProductUrl(string handle);
    Task<ZohoMailResult> SendAsync(string recipient, string title, string url, QuoteRecord quote, MockupDocument document, CancellationToken ct);
}

public sealed class ProductionQuoteSource : IQuoteSourcePort
{
    public Task<byte[]> DownloadAsync(string url, CancellationToken ct) => SourcePreprocessor.DownloadPublicAsync(url, ct);
}
public sealed class ProductionQuoteAi(OpenAIPrompt ai) : IQuoteAiPort
{
    public Task<string> ClassifyLogoAsync(string p, string u, CancellationToken c) => ai.ClassifyLogoAsync(p, u, c);
    public Task<string> SelectSourceAsync(string p, IReadOnlyList<string> urls, CancellationToken c) => ai.SelectSourceAsync(p, urls, c);
    public Task<MockupContent> PlanAsync(string p, string u, CancellationToken c) => ai.GetMockupContentAsync(p, u, c);
    public Task<string> RewriteAsync(string p, string u, CancellationToken c) => ai.RewriteDescriptionAsync(p, u, c);
    public Task<string> VerifyAsync(string p, string u, byte[] b, CancellationToken c) => ai.VerifyMockupAsync(p, u, b, c);
}
public sealed class ProductionQuoteImage : IQuoteImagePort
{
    private readonly Func<byte[], string, CancellationToken, Task<byte[]>> chatGptGenerate;
    private readonly Func<byte[], string, CancellationToken, Task<byte[]>> openAiGenerate;
    private readonly Func<byte[], string, CancellationToken, Task<byte[]>>? editsGenerate;
    private readonly QuoteImageOptions options;

    public ProductionQuoteImage(Func<ChatGptPrompt> image, Func<OpenAIPrompt> openAi, QuoteImageOptions options,
        Func<OpenAIImageEditsClient>? edits = null)
    {
        this.options = options;
        chatGptGenerate = async (source, prompt, ct) =>
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
            await File.WriteAllBytesAsync(path, source, ct);
            try { return await image().ChatGPTEditGenImageAsync(path, prompt, ct); }
            finally { File.Delete(path); }
        };
        openAiGenerate = (source, prompt, ct) => openAi().GenImageAsync(prompt, SourcePreprocessor.DataUri(source), ct);
        if (edits != null) editsGenerate = (source, prompt, ct) => edits().GenerateAsync(source, prompt, ct);
    }

    public ProductionQuoteImage(Func<byte[], string, CancellationToken, Task<byte[]>> chatGptGenerate,
        Func<byte[], string, CancellationToken, Task<byte[]>> openAiGenerate, QuoteImageOptions options,
        Func<byte[], string, CancellationToken, Task<byte[]>>? editsGenerate = null)
    {
        this.chatGptGenerate = chatGptGenerate;
        this.openAiGenerate = openAiGenerate;
        this.editsGenerate = editsGenerate;
        this.options = options;
    }

    public async Task<byte[]> GenerateAsync(byte[] source, string prompt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        options.Validate();
        ct.ThrowIfCancellationRequested();
        // Explicit routing; never fall back to a second paid provider after a failure.
        return options.ValidatedProvider switch
        {
            QuoteImageProvider.OpenAi => await openAiGenerate(source, prompt, ct),
            QuoteImageProvider.OpenAiEdits => await (editsGenerate ?? throw new InvalidOperationException("Image edits provider is not registered."))(source, prompt, ct),
            QuoteImageProvider.ChatGpt => await chatGptGenerate(source, prompt, ct),
            _ => throw new InvalidOperationException("Unknown image provider.")
        };
    }
}

public enum QuoteImageProvider { ChatGpt, OpenAi, OpenAiEdits }

public sealed class QuoteImageOptions
{
    public string Provider { get; set; } = "chatgpt";
    public OpenAIImageEditsOptions Edits { get; set; } = new();

    public QuoteImageProvider ValidatedProvider => Provider?.Trim().ToLowerInvariant() switch
    {
        "chatgpt" => QuoteImageProvider.ChatGpt,
        "openai" => QuoteImageProvider.OpenAi,
        "openai-edits" => QuoteImageProvider.OpenAiEdits,
        _ => throw new InvalidOperationException("QuoteImage:Provider must be 'chatgpt', 'openai' or 'openai-edits'.")
    };

    public void Validate()
    {
        if (ValidatedProvider == QuoteImageProvider.OpenAiEdits)
            _ = (Edits ?? throw new InvalidOperationException("QuoteImage:Edits is required.")).Validate();
    }
}

public sealed class ProductionQuoteMail(ZohoMailSender mail) : IQuoteMailPort
{
    public string ProductUrl(string handle) => mail.ProductUrl(handle);
    public Task<ZohoMailResult> SendAsync(string r, string t, string u, QuoteRecord q, MockupDocument d, CancellationToken c) => mail.SendAsync(r, t, u, q, d, c);
}

public interface IQuoteMockupProcessor
{
    Task<string> RunManualAsync(long quoteId, CancellationToken ct);
    Task<bool> StepAsync(CancellationToken ct, long? quoteId = null);
    Task RetryProductsAsync(CancellationToken ct);
}

public sealed class QuoteMockupProcessorAdapter(QuoteMockupProcessor processor) : IQuoteMockupProcessor
{
    public Task<string> RunManualAsync(long quoteId, CancellationToken ct) => processor.RunManualAsync(quoteId, ct);
    public Task<bool> StepAsync(CancellationToken ct, long? quoteId = null) => processor.StepAsync(ct, quoteId);
    public Task RetryProductsAsync(CancellationToken ct) => processor.RetryProductsAsync(ct);
}

public static class QuoteProcessorRegistration
{
    public static IServiceCollection AddQuoteProcessor(this IServiceCollection services)
    {
        services.AddScoped<IQuoteSourcePort, ProductionQuoteSource>();
        services.AddScoped<IQuoteAiPort, ProductionQuoteAi>();
        services.AddScoped<IQuoteImagePort>(sp => new ProductionQuoteImage(
            () => sp.GetRequiredService<ChatGptPrompt>(), () => sp.GetRequiredService<OpenAIPrompt>(),
            sp.GetRequiredService<QuoteImageOptions>(), () => sp.GetRequiredService<OpenAIImageEditsClient>()));
        services.AddScoped<IQuoteMailPort, ProductionQuoteMail>();
        services.AddScoped<Func<ShopifyGraphQL>>(sp => sp.GetRequiredService<ShopifyGraphQL>);
        services.AddScoped<IQuoteShopifyPort>(sp => new ProductionQuoteShopify(sp.GetRequiredService<Func<ShopifyGraphQL>>()));
        services.AddScoped<QuoteMockupProcessor>();
        services.AddScoped<IQuoteMockupProcessor, QuoteMockupProcessorAdapter>();
        // Production provider ports resolve through existing concrete DI registrations.
        return services;
    }
}

public sealed class QuoteProcessorRuntimeAdapter : IQuoteProcessorRuntime
{
    private readonly Func<CrmDbContext, long, CancellationToken, Task<bool>> execute;
    public QuoteProcessorRuntimeAdapter(Func<CrmDbContext, long, CancellationToken, Task<bool>> execute) => this.execute = execute;
    public Task<bool> StepAsync(CrmDbContext db, long quoteId, CancellationToken ct) => execute(db, quoteId, ct);
}
