using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;
using ShopifyCrm.Services;
using Serilog;
using Microsoft.Extensions.Configuration;
var bootstrapConfiguration = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", optional: true)
    .AddJsonFile($"appsettings.{Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production"}.json", optional: true)
    .AddEnvironmentVariables()
    .Build();
var rawExceptionOptIn = bootstrapConfiguration.GetValue("Diagnostics:RawExceptionOptIn", false);
var legacyRawExceptionOptIn = Environment.GetEnvironmentVariable("SHOPIFYCRM_RAW_EXCEPTION_OPT_IN");
if (legacyRawExceptionOptIn is not null)
    rawExceptionOptIn = string.Equals(legacyRawExceptionOptIn, "true", StringComparison.OrdinalIgnoreCase);
var rawExceptionPath = bootstrapConfiguration["Diagnostics:RawExceptionLogPath"]
    ?? Environment.GetEnvironmentVariable("SHOPIFYCRM_RAW_EXCEPTION_LOG_PATH");
Log.Logger = SafeLogging.Create(rawExceptionPath: rawExceptionPath, rawExceptionOptIn: rawExceptionOptIn);
var startupCorrelationId = "startup-" + Guid.NewGuid().ToString("N");
try
{
    Log.Information("Application starting at {Step}.", "startup");
    var builder = WebApplication.CreateBuilder(args);
    builder.Logging.ClearProviders();
    builder.Services.AddSerilog(Log.Logger, dispose: false);

    // Add services to the container.
    builder.Services.AddControllersWithViews();

    var syncOptions = builder.Configuration.GetSection("QuoteSync").Get<QuoteSyncOptions>() ?? new();
    var openAIOptions = builder.Configuration.GetSection("OpenAI").Get<OpenAIOptions>() ?? new();
    var quoteImageOptions = builder.Configuration.GetSection("QuoteImage").Get<QuoteImageOptions>() ?? new();
    quoteImageOptions.Validate();
    var customAiOptions = builder.Configuration.GetSection("CustomAI").Get<CustomAiOptions>() ?? new();
    var klaviyoOptions = builder.Configuration.GetSection("KlaviyoApi").Get<KlaviyoOptions>() ?? new();
    builder.Services.AddSingleton(syncOptions);
    builder.Services.AddSingleton(openAIOptions);
    builder.Services.AddSingleton(quoteImageOptions);
    builder.Services.AddSingleton(customAiOptions);
    builder.Services.AddSingleton(klaviyoOptions);
    builder.Services.AddHttpClient<KlaviyoRuntime>(client => client.Timeout = TimeSpan.FromSeconds(30));
    builder.Services.AddHttpClient<CustomAiClient>(client => client.Timeout = TimeSpan.FromSeconds(customAiOptions.TimeoutSeconds));
    builder.Services.AddSingleton(new ConversationOptions { PollIntervalSeconds = Math.Clamp(builder.Configuration.GetValue("CustomAI:PollIntervalSeconds", 60), 30, 300), StoragePath = builder.Configuration.GetValue<string>("CustomAI:AttachmentStoragePath") ?? "" });
    // Configuration precedence follows ASP.NET Core providers: environment/command line override appsettings.json.
    // One activation flag gates both production new-email delivery and FlowTest; missing flag fails closed.
    builder.Services.AddSingleton(new FlowTestEmailAllowlist(
        builder.Configuration.GetSection("FlowTest:AllowedEmails").Get<string[]>(),
        builder.Configuration.GetValue("userAllowList", false)));
    var zohoMailOptions = builder.Configuration.GetSection("ZohoMail").Get<ZohoMailOptions>() ?? new();
    zohoMailOptions.Validate();
    builder.Services.AddSingleton(new ZohoPollingOptions { PollIntervalSeconds = builder.Configuration.GetValue("CustomAI:PollIntervalSeconds", 60), AccountId = zohoMailOptions.AccountId });
    builder.Services.AddSingleton<AttachmentStorage>();
    builder.Services.AddScoped<IConversationStore, EfConversationStore>();
    builder.Services.AddScoped<ConversationOrchestrator>();
    builder.Services.AddScoped<IConversationAi>(sp => sp.GetRequiredService<CustomAiClient>());
    builder.Services.AddScoped<IReplyDelivery>(sp => sp.GetRequiredService<ReplyDeliveryService>());
    builder.Services.AddScoped<ConversationOperations>();
    builder.Services.AddSingleton(builder.Configuration.GetSection("NoResponsePolicy").Get<NoResponsePolicyOptions>() ?? new());
    builder.Services.AddSingleton<IZohoReadClient, ZohoHttpClient>();
    builder.Services.AddScoped<ReplyMessageAnalysis>();
    builder.Services.AddScoped<ZohoReplyRuntime>();
    builder.Services.AddScoped<IZohoReplyRuntime>(sp => sp.GetRequiredService<ZohoReplyRuntime>());
    var zohoReplyWorkerOptions = builder.Configuration.GetSection("ZohoReplyWorker").Get<ZohoReplyWorkerOptions>() ?? new();
    builder.Services.AddSingleton(zohoReplyWorkerOptions);
    builder.Services.AddHostedService<ZohoReplyWorker>();
    builder.Services.AddScoped<ZohoReplyDelivery>();
    builder.Services.AddScoped<ReplyDeliveryService>();
    builder.Services.AddScoped<IQuoteMockupRevisionFlow, QuoteMockupRevisionFlow>();
    builder.Services.AddQuoteProcessor();
    builder.Services.AddScoped<ZohoAttachmentOrchestrator>();
    var replyOnly = builder.Configuration.GetValue("Diagnostics:ReplyOnly", false)
        || string.Equals(Environment.GetEnvironmentVariable("SHOPIFYCRM_REPLY_ONLY"), "true", StringComparison.OrdinalIgnoreCase);
    if (!replyOnly)
        builder.Services.AddHostedService<NoResponseReminderWorker>();
    builder.Services.AddSingleton(builder.Configuration.GetSection("ClarificationEmail").Get<ClarificationEmailOptions>() ?? new());
    builder.Services.AddSingleton(zohoMailOptions);
    builder.Services.AddSingleton(builder.Configuration.GetSection("ZohoOAuth").Get<ZohoOAuthOptions>() ?? new());
    builder.Services.AddHttpClient<ZohoMailSender>(client => client.Timeout = TimeSpan.FromSeconds(30));
    builder.Services.AddHttpClient<ZohoOAuthClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
    builder.Services.AddSingleton<ZohoAccessTokenProvider>();
    builder.Services.AddHttpClient<ZohoHttpClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
    builder.Services.AddScoped<ClarificationEmail>();
    var shopifyOptions = builder.Configuration.GetSection("Shopify").Get<ShopifyOptions>() ?? new();
    builder.Services.AddSingleton(shopifyOptions);
    builder.Services.AddHttpClient<ShopifyGraphQL>()
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    builder.Services.AddHttpClient<OpenAIPrompt>(client => client.Timeout = TimeSpan.FromSeconds(600));
    builder.Services.AddHttpClient<OpenAIImageEditsClient>(client => client.Timeout = OpenAIImageEditsClient.RequestTimeout)
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    builder.Services.AddScoped<ChatGptPrompt>(_ =>
    {
        var cookiePath = Path.Combine(AppContext.BaseDirectory, "cookies.txt");
        var cookies = File.ReadAllText(cookiePath);
        if (string.IsNullOrWhiteSpace(cookies))
            throw new InvalidOperationException($"Cookie file '{cookiePath}' must not be empty or whitespace.");
        return new ChatGptPrompt(cookies);
    });
        
    builder.Services.AddDbContextFactory<CrmDbContext>(options => options.UseNpgsql(builder.Configuration.GetConnectionString("Crm")));

    builder.Services.AddScoped<ZohoReplyReadbackService>();
    builder.Services.AddHttpClient<SignCustomiserApi>(client => client.Timeout = TimeSpan.FromSeconds(60));
    builder.Services.AddHostedService<QuoteSyncWorker>();
    builder.Services.AddSingleton(builder.Configuration.GetSection("QuoteMockupWorker").Get<QuoteMockupWorkerOptions>() ?? new());
    builder.Services.AddHostedService<QuoteMockupWorker>();

    var app = builder.Build();

    await DatabaseMigrationStartup.ApplyIfEnabledAsync(app.Configuration.GetValue("Database:ApplyMigrationsOnStartup", false), async cancellationToken =>
    {
        if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Crm")))
            throw new InvalidOperationException("Database:ApplyMigrationsOnStartup requires ConnectionStrings:Crm to be configured.");

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        await DatabaseMigrationStartup.MigrateAsync(_ => db.Database.MigrateAsync(cancellationToken), Log.Logger, cancellationToken, configuredOptIn: true, correlationId: startupCorrelationId);
    });

    // Configure the HTTP request pipeline.
    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Home/Error");
        // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
        app.UseHsts();
    }

    app.UseHttpsRedirection();
    app.UseRouting();

    app.UseAuthorization();
    app.MapControllers();

    app.MapStaticAssets();

    app.MapControllerRoute(
        name: "default",
        pattern: "{controller=Home}/{action=Index}/{id?}")
        .WithStaticAssets();


    app.Run();


}
catch (Exception ex)
{
    SafeLogging.RecordApplicationTerminated(Log.Logger, ex, startupCorrelationId);
    throw;
}
finally
{
    Log.Information("Application stopping at {Step}.", "shutdown");
    Log.CloseAndFlush();
}
