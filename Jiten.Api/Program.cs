using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Hangfire;
using Hangfire.PostgreSql;
using Jiten.Api.Helpers;
using Jiten.Api.Jobs;
using Jiten.Core.Data.FSRS;
using Jiten.Api.Services;
using Jiten.Api.Services.Transcription;
using Jiten.Api.Services.Notices;
using Jiten.Api.Telemetry;
using Jiten.Api.Authentication;
using Jiten.Core;
using Jiten.Parser;
using Jiten.Core.Data.Authentication;
using Jiten.Core.Data.WebNovel;
using Jiten.Core.Jimaku;
using Jiten.Core.WebNovel;
using Jiten.Core.YouTube;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Jiten.Api.Middleware;
using StackExchange.Redis;
using IPNetwork = Microsoft.AspNetCore.HttpOverrides.IPNetwork;

ThreadPool.SetMinThreads(64, 64);

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddJsonFile(Path.Combine(Environment.CurrentDirectory, "..", "Shared", "sharedsettings.json"), optional: true,
                                  reloadOnChange: true);
builder.Configuration.AddJsonFile("sharedsettings.json", optional: true, reloadOnChange: true);
builder.Configuration.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
builder.Configuration.AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", optional: true, reloadOnChange: true);
builder.Configuration.AddEnvironmentVariables();

// Lock down the native image decoder before anything can hand it an uploaded file.
ImageMagickHardening.Configure();

// Suppress verbose HTTP client logging
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);

builder.Services.AddControllers(options => { options.MaxModelBindingCollectionSize = 10_000; }).AddJsonOptions(options =>
{
    options.JsonSerializerOptions.NumberHandling =
        JsonNumberHandling.AllowNamedFloatingPointLiterals;
}).ConfigureApiBehaviorOptions(options =>
{
    var defaultFactory = options.InvalidModelStateResponseFactory;
    options.InvalidModelStateResponseFactory = context =>
    {
        var errors = context.ModelState
                            .Where(e => e.Value?.Errors.Count > 0)
                            .Take(5)
                            .Select(e => $"{e.Key}: {e.Value!.Errors[0].ErrorMessage}");
        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
               .CreateLogger("Jiten.Api.ModelValidation")
               .LogWarning("Request rejected by model validation: {Path} {Errors}",
                           context.HttpContext.Request.Path.Value, string.Join(" | ", errors));
        return defaultFactory(context);
    };
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1",
                 new Microsoft.OpenApi.Models.OpenApiInfo
                 {
                     Title = "Jiten API", Version = "v1",
                     Description = "OpenAPI documentation for Jiten. Use the Authorize button to provide a Bearer token. " +
                                   "Decks, vocabulary lists, frequency lists and statistics are licensed under CC BY-SA 4.0. " +
                                   "Example sentences and generated audio are not covered by that licence. " +
                                   "Bulk downloading is not allowed: https://jiten.moe/guides/api-and-scraping",
                     Contact = new Microsoft.OpenApi.Models.OpenApiContact { Name = "Jiten", Url = new Uri("https://jiten.moe") },
                     License = new Microsoft.OpenApi.Models.OpenApiLicense
                               {
                                   Name = "CC BY-SA 4.0 (data)", Url = new Uri("https://creativecommons.org/licenses/by-sa/4.0/")
                               }
                 });

    c.UseInlineDefinitionsForEnums();
    c.EnableAnnotations();

    c.CustomSchemaIds(SwaggerSchemaId.For);
    c.SchemaFilter<EnumSchemaFilter>();
    c.DocumentFilter<EnumDocumentFilter>();

    // Include XML comments if the XML file exists (improves schemas and descriptions)
    var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        c.IncludeXmlComments(xmlPath, includeControllerXmlComments: true);
    }

    // JWT Bearer auth definition so Swagger UI shows the lock icon and sends the token
    var securityScheme = new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                         {
                             Name = "Authorization", Description = "Enter 'Bearer' [space] and then your JWT token.",
                             In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                             Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
                             Reference = new Microsoft.OpenApi.Models.OpenApiReference
                                         {
                                             Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme, Id = "Bearer"
                                         }
                         };

    c.AddSecurityDefinition("Bearer", securityScheme);
    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement { { securityScheme, new List<string>() } });

    // API Key auth definition (X-Api-Key header)
    var apiKeyScheme = new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                       {
                           Description =
                               "API Key needed to access the endpoints. Use the 'X-Api-Key' header or 'Authorization: ApiKey <key>'.",
                           Name = "X-Api-Key", In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                           Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
                           Reference = new Microsoft.OpenApi.Models.OpenApiReference
                                       {
                                           Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme, Id = "ApiKey"
                                       }
                       };
    c.AddSecurityDefinition("ApiKey", apiKeyScheme);

    // Allow either Bearer OR ApiKey for endpoints
    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement { { apiKeyScheme, new List<string>() } });
});

builder.Services.AddHttpClient();
builder.Services.AddHttpClient("Voicevox", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["VoicevoxUrl"] ?? "http://localhost:50021");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton<ITtsService, TtsService>();
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.Configure<Jiten.Api.Services.Worker.WorkerOptions>(builder.Configuration.GetSection("Worker"));
builder.Services.AddSingleton<Jiten.Api.Services.Worker.IWorkerJobQueue, Jiten.Api.Services.Worker.RedisWorkerJobQueue>();
builder.Services.AddSingleton<Jiten.Api.Services.Worker.SpeechVoiceCatalog>();
builder.Services.AddSingleton<Jiten.Api.Services.Worker.SpeechWordInputCatalog>();
builder.Services.AddScoped<Jiten.Api.Services.Worker.SpeechWordInputService>();
builder.Services.AddSingleton<Jiten.Api.Services.UserVoices.UserVoiceService>();
builder.Services.AddSingleton<Jiten.Api.Services.Worker.WorkerSpeechService>();
builder.Services.AddSingleton<Jiten.Api.Services.Worker.IWorkerJobHandler>(sp => sp.GetRequiredService<Jiten.Api.Services.Worker.WorkerSpeechService>());
builder.Services.AddSingleton<Jiten.Api.Services.Worker.WorkerJobRouter>();
builder.Services.AddSingleton<Jiten.Api.Services.Worker.WorkerLeaseService>();
builder.Services.AddHostedService<Jiten.Api.Services.Worker.WorkerJobRouterStartup>();
builder.Services.AddScoped<Jiten.Api.Services.Worker.SpeechClipReportService>();
builder.Services.AddSingleton<Jiten.Api.Services.Worker.WorkerTokenAuthenticator>();
builder.Services.AddScoped<Jiten.Api.Controllers.WorkerTokenFilter>();
builder.Services.AddTranscription(builder.Configuration);

builder.Services.AddWebNovelSources();

builder.Services.Configure<YtDlpOptions>(builder.Configuration.GetSection("YtDlp"));
builder.Services.Configure<YouTubeOptions>(builder.Configuration.GetSection("YouTube"));
builder.Services.Configure<FsrsAutoOptimiseOptions>(builder.Configuration.GetSection("Fsrs:AutoOptimise"));
builder.Services.AddHttpClient("YouTube", client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Jiten/1.0");
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton<YtDlpClient>(sp =>
    new YtDlpClient(sp.GetRequiredService<IOptions<YtDlpOptions>>().Value,
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient("YouTube")));
builder.Services.AddSingleton<YouTubeFeedReader>(sp =>
    new YouTubeFeedReader(sp.GetRequiredService<IHttpClientFactory>().CreateClient("YouTube")));
builder.Services.AddSingleton<YouTubeSourceRegistrar>();
builder.Services.AddSingleton<SpeechStatsComputer>(async items =>
{
    var stats = await SubtitleMoraRateCalculator.ComputeAsync(items);
    return (stats.DurationMs, stats.MoraCount);
});
builder.Services.AddTransient<YouTubeDrainService>(sp =>
    new YouTubeDrainService(sp.GetRequiredService<IDbContextFactory<JitenDbContext>>(),
                            sp.GetRequiredService<YtDlpClient>(),
                            sp.GetRequiredService<SpeechStatsComputer>(),
                            Path.Join(builder.Configuration["StaticFilesPath"], "tmp", "youtube"),
                            TimeSpan.FromMilliseconds(sp.GetRequiredService<IOptions<YouTubeOptions>>().Value.DelayMs),
                            sp.GetRequiredService<ILogger<YouTubeDrainService>>()));
builder.Services.AddHttpClient("Jimaku", client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Jiten/1.0");
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddSingleton<JimakuClient>(sp =>
    new JimakuClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient("Jimaku"),
                     builder.Configuration["JimakuApiKey"] ?? string.Empty,
                     sp.GetRequiredService<ILogger<JimakuClient>>()));
builder.Services.AddSingleton<EpisodeAiringLookup>(sp =>
    new EpisodeAiringLookup(sp.GetRequiredService<IHttpClientFactory>().CreateClient(),
                            builder.Configuration["TmdbApiKey"] ?? string.Empty,
                            sp.GetRequiredService<ILogger<EpisodeAiringLookup>>()));
builder.Services.AddSingleton<JimakuAiringCache>();
builder.Services.AddScoped<JimakuTriageService>();
builder.Services.AddScoped<Jiten.Api.Controllers.IngestKeyFilter>();

// Shared secret sent by the Nuxt SSR server (X-Internal-Ssr-Key) so first-party server
// rendering is exempt from the per-IP anonymous rate limit. Without this, every anonymous
// SSR request lands in one partition (the SSR host's IP as seen past the reverse proxy) and
// saturates the limit, leaving logged-out pages and OG images data-less. Empty disables it.
var internalSsrKey = new InternalSsrKey(builder.Configuration["SsrBypassKey"]);
builder.Services.AddSingleton(internalSsrKey);

bool IsTrustedSsr(HttpContext ctx) => internalSsrKey.IsTrusted(ctx);

var rateLimitTrustedIps = (builder.Configuration["RateLimitTrustedIps"] ?? "")
                          .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .ToHashSet();

bool IsTrustedIp(HttpContext ctx) => rateLimitTrustedIps.Count > 0 && rateLimitTrustedIps.Contains(GetClientIp(ctx));

bool IsFirstPartyBrowser(HttpContext ctx) =>
    !ctx.User.HasClaim("auth_scheme", "ApiKey") && ctx.Request.Headers.Origin.ToString() == "https://jiten.moe";

/// <summary>Matches the scheme only; the ID in an extension origin is random per install, and per launch in WebKit browsers.</summary>
static bool IsBrowserExtensionOrigin(string origin) =>
    origin.StartsWith("chrome-extension://", StringComparison.Ordinal) ||
    origin.StartsWith("moz-extension://", StringComparison.Ordinal) ||
    origin.StartsWith("safari-web-extension://", StringComparison.Ordinal);

builder.Services.AddSingleton(new DeckQuotaExemption(ctx => IsTrustedSsr(ctx) || IsTrustedIp(ctx)));
builder.Services.Configure<DeckAccessOptions>(builder.Configuration.GetSection(DeckAccessOptions.SectionName));
builder.Services.PostConfigure<DeckAccessOptions>(o => o.GuestCheck &= RecaptchaValidator.IsConfigured(builder.Configuration));
builder.Services.AddScoped<IDeckAccessBudget, DeckAccessBudget>();
builder.Services.AddScoped<DeckQuotaFilter>();
builder.Services.AddScoped<DeckDownloadQuotaFilter>();
builder.Services.AddScoped<KanjiListQuotaFilter>();
builder.Services.AddScoped<DeckRowBudgetFilter>();

// OpenTelemetry Configuration
var otelConfig = builder.Configuration.GetSection("OpenTelemetry");
var enableOtlpExporter = otelConfig.GetValue<bool>("EnableOtlpExporter");

if (enableOtlpExporter)
{
    var serviceName = otelConfig["ServiceName"] ?? "Jiten.Api";
    var serviceVersion = otelConfig["ServiceVersion"] ?? "1.0.0";
    var enableConsoleExporter = otelConfig.GetValue<bool>("EnableConsoleExporter");

    var resourceBuilder = ResourceBuilder.CreateDefault()
                                         .AddService(serviceName: serviceName, serviceVersion: serviceVersion)
                                         .AddAttributes(new Dictionary<string, object>
                                                        {
                                                            ["deployment.environment"] = builder.Environment.EnvironmentName,
                                                            ["host.name"] = Environment.MachineName
                                                        });

    // Configure OpenTelemetry Tracing
    builder.Services.AddOpenTelemetry()
           .WithTracing(tracerProviderBuilder =>
           {
               tracerProviderBuilder
                   .SetResourceBuilder(resourceBuilder)
                   .AddAspNetCoreInstrumentation(options =>
                   {
                       options.RecordException = true;
                       options.Filter = httpContext =>
                       {
                           // Exclude health checks and static files from tracing
                           var path = httpContext.Request.Path.Value ?? "";
                           return !path.Contains("/health") && !path.Contains("/static") && !path.StartsWith("/swagger");
                       };
                       options.EnrichWithHttpRequest = (activity, request) =>
                       {
                           activity.SetTag("client.address", ClientIp.Resolve(request.HttpContext));
                           var userAgent = request.Headers.UserAgent.ToString();
                           if (userAgent.Length > 0) activity.SetTag("user_agent.original", userAgent);
                           var clientName = request.Headers["X-Client-Name"].ToString();
                           if (clientName.Length > 0) activity.SetTag("client.name", clientName);
                           var origin = request.Headers.Origin.ToString();
                           if (origin.Length > 0) activity.SetTag("http.request.header.origin", origin);
                           if (IsTrustedSsr(request.HttpContext)) activity.SetTag("ssr.internal", true);
                       };
                       // Authentication runs after the request hook, so identity tags only exist on the response side.
                       options.EnrichWithHttpResponse = (activity, response) =>
                       {
                           var user = response.HttpContext.User;
                           var userId = user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                           if (userId is null) return;
                           activity.SetTag("enduser.id", userId);
                           activity.SetTag("auth.scheme", user.FindFirst("auth_scheme")?.Value ?? "Jwt");
                           activity.SetTag("rate_limit.tier", user.FindFirst("rate_limit_tier")?.Value ?? "Default");
                           var apiKeyId = user.FindFirst("api_key_id")?.Value;
                           if (apiKeyId is not null) activity.SetTag("api_key.id", apiKeyId);
                       };
                   })
                   .AddSource(HangfireActivityFilter.SourceName)
                   .AddHttpClientInstrumentation(options => { options.RecordException = true; })
                   .AddProcessor(new ProbeStatusProcessor())
                   .AddEntityFrameworkCoreInstrumentation(options => { options.SetDbStatementForText = true; });

               if (enableConsoleExporter)
               {
                   tracerProviderBuilder.AddConsoleExporter();
               }

               var otlpEndpoint = otelConfig["Otlp:Endpoint"];
               var otlpHeaders = otelConfig["Otlp:Headers"];
               var otlpProtocol = otelConfig["Otlp:Protocol"];

               tracerProviderBuilder.AddOtlpExporter(options =>
               {
                   if (!string.IsNullOrEmpty(otlpEndpoint))
                   {
                       options.Endpoint = new Uri(otlpEndpoint);
                   }

                   if (!string.IsNullOrEmpty(otlpHeaders))
                   {
                       options.Headers = otlpHeaders;
                   }

                   options.Protocol = otlpProtocol?.ToLower() == "http"
                       ? OtlpExportProtocol.HttpProtobuf
                       : OtlpExportProtocol.Grpc;
               });
           })
           .WithMetrics(meterProviderBuilder =>
           {
               meterProviderBuilder
                   .SetResourceBuilder(resourceBuilder)
                   .AddAspNetCoreInstrumentation()
                   .AddHttpClientInstrumentation()
                   .AddRuntimeInstrumentation()
                   .AddMeter(CoverageJourneyService.MeterName)
                   .AddMeter(Jiten.Api.Services.Stripe.BillingTelemetry.MeterName)
                   .AddMeter(RateLimitTelemetry.MeterName);

               if (enableConsoleExporter)
               {
                   meterProviderBuilder.AddConsoleExporter();
               }

               var otlpEndpoint = otelConfig["Otlp:Endpoint"];
               var otlpHeaders = otelConfig["Otlp:Headers"];
               var otlpProtocol = otelConfig["Otlp:Protocol"];

               meterProviderBuilder.AddOtlpExporter(options =>
               {
                   if (!string.IsNullOrEmpty(otlpEndpoint))
                   {
                       options.Endpoint = new Uri(otlpEndpoint);
                   }

                   if (!string.IsNullOrEmpty(otlpHeaders))
                   {
                       options.Headers = otlpHeaders;
                   }

                   options.Protocol = otlpProtocol?.ToLower() == "http"
                       ? OtlpExportProtocol.HttpProtobuf
                       : OtlpExportProtocol.Grpc;
               });
           });

    // Configure OpenTelemetry Logging
    builder.Logging.ClearProviders();
    // Keep a console sink alongside OTLP: when the OTLP pipeline is the only sink, an outage or a
    // process death leaves `docker logs` empty and the incident unreconstructable.
    builder.Logging.AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
        options.UseUtcTimestamp = true;
    });
    builder.Logging.AddOpenTelemetry(options =>
    {
        options.SetResourceBuilder(resourceBuilder);
        options.IncludeFormattedMessage = true;
        options.IncludeScopes = true;
        options.ParseStateValues = true;

        if (enableConsoleExporter)
        {
            options.AddConsoleExporter();
        }

        var otlpEndpoint = otelConfig["Otlp:Endpoint"];
        var otlpHeaders = otelConfig["Otlp:Headers"];
        var otlpProtocol = otelConfig["Otlp:Protocol"];

        options.AddOtlpExporter(exporterOptions =>
        {
            if (!string.IsNullOrEmpty(otlpEndpoint))
            {
                exporterOptions.Endpoint = new Uri(otlpEndpoint);
            }

            if (!string.IsNullOrEmpty(otlpHeaders))
            {
                exporterOptions.Headers = otlpHeaders;
            }

            exporterOptions.Protocol = otlpProtocol?.ToLower() == "http"
                ? OtlpExportProtocol.HttpProtobuf
                : OtlpExportProtocol.Grpc;
        });
    });
}

if (!builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddDbContextFactory<JitenDbContext>(options =>
                                                             options.UseNpgsql(builder.Configuration.GetConnectionString("JitenDatabase"),
                                                                               o =>
                                                                               {
                                                                                   o.UseQuerySplittingBehavior(QuerySplittingBehavior
                                                                                       .SplitQuery);
                                                                               }));

    builder.Services.AddDbContextFactory<UserDbContext>(options => options.UseNpgsql(builder.Configuration.GetConnectionString("JitenDatabase"),
                                                                                     o =>
                                                                                     {
                                                                                         o.UseQuerySplittingBehavior(QuerySplittingBehavior
                                                                                             .SplitQuery);
                                                                                     }));
}

// Authentication

builder.Services.AddIdentity<User, IdentityRole>(options =>
       {
           // Password settings
           options.Password.RequireDigit = true;
           options.Password.RequireLowercase = true;
           options.Password.RequireUppercase = true;
           options.Password.RequireNonAlphanumeric = false;
           options.Password.RequiredLength = 10;

           // Lockout settings
           options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
           options.Lockout.MaxFailedAccessAttempts = 5;
           options.Lockout.AllowedForNewUsers = true;

           // User settings
           options.User.RequireUniqueEmail = true;
           options.SignIn.RequireConfirmedEmail = true;
       })
       .AddEntityFrameworkStores<UserDbContext>()
       .AddDefaultTokenProviders();

var jwtSettings = builder.Configuration.GetSection("JwtSettings");
var secretKey = jwtSettings["Secret"];
if (string.IsNullOrEmpty(secretKey) || secretKey.Length < 32)
{
    throw new
        InvalidOperationException("JWT Secret Key is not configured or is too short. It must be at least 32 characters long for HS256.");
}

var key = Encoding.ASCII.GetBytes(secretKey);

builder.Services.AddAuthentication(options =>
       {
           options.DefaultAuthenticateScheme = "Smart";
           options.DefaultChallengeScheme = "Smart";
           options.DefaultScheme = "Smart";
       })
       .AddPolicyScheme("Smart", "JWT or API Key", options =>
       {
           options.ForwardDefaultSelector = context =>
           {
               if (context.Request.Headers.ContainsKey("X-Api-Key"))
                   return "ApiKey";
               var auth = context.Request.Headers["Authorization"].FirstOrDefault();
               if (!string.IsNullOrEmpty(auth) && auth.StartsWith("ApiKey ", StringComparison.OrdinalIgnoreCase))
                   return "ApiKey";
               return JwtBearerDefaults.AuthenticationScheme;
           };
       })
       .AddJwtBearer(options =>
       {
           options.SaveToken = true;
           options.RequireHttpsMetadata = builder.Environment.IsProduction();
           options.TokenValidationParameters = new TokenValidationParameters
                                               {
                                                   ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true,
                                                   ValidateIssuerSigningKey = true, ValidIssuer = jwtSettings["Issuer"],
                                                   ValidAudience = jwtSettings["Audience"],
                                                   IssuerSigningKey = new SymmetricSecurityKey(key), ClockSkew = TimeSpan.Zero
                                               };
       })
       .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>("ApiKey", options => { options.HeaderName = "X-Api-Key"; });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("RequiresAdmin", policy => policy.RequireRole(nameof(UserRole.Administrator)));

    options.AddPolicy("RequiresAccountSession", policy => policy.RequireAssertion(ctx =>
        ctx.User.Identity?.IsAuthenticated == true && !ctx.User.HasClaim("auth_scheme", "ApiKey")));

    options.AddPolicy("RequiresResearcher", policy => policy.RequireAssertion(ctx =>
        ctx.User.IsInRole(nameof(UserRole.Administrator)) ||
        ctx.User.HasClaim("rate_limit_tier", nameof(RateLimitTier.Researcher)) ||
        ctx.User.HasClaim("rate_limit_tier", nameof(RateLimitTier.Unlimited))));
});

builder.Services.AddScoped<TokenService>();
builder.Services.AddSingleton<ApiKeyService>();
builder.Services.AddScoped<Microsoft.AspNetCore.Identity.UI.Services.IEmailSender, Jiten.Api.Services.EmailService>();
builder.Services.AddScoped<Jiten.Api.Services.IEmailService, Jiten.Api.Services.EmailService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
builder.Services.AddScoped<ICardBatchService, CardBatchService>();
builder.Services.AddScoped<IKnownWordAmountService, KnownWordAmountService>();
builder.Services.AddScoped<IKanjiKnowledgeService, KanjiKnowledgeService>();
builder.Services.AddScoped<ICardChangeNotifier, CardChangeNotifier>();
builder.Services.AddSingleton<IKanjiConfusableService, KanjiConfusableService>();
builder.Services.AddScoped<IKanjiWritingWordService, KanjiWritingWordService>();
builder.Services.AddScoped<IKanjiCardContentService, KanjiCardContentService>();
builder.Services.AddScoped<IKanjiDeckResolver, KanjiDeckResolver>();
builder.Services.AddScoped<IKanjiDeckListService, KanjiDeckListService>();
builder.Services.AddScoped<IKanjiGateService, KanjiGateService>();
builder.Services.AddScoped<IComponentGateService, ComponentGateService>();
builder.Services.AddScoped<ITrackedWordsLoader, TrackedWordsLoader>();
builder.Services.AddScoped<IOnboardingStore, OnboardingStore>();
builder.Services.AddSingleton<Jiten.Api.Services.WordCheck.IWordCheckPool, Jiten.Api.Services.WordCheck.WordCheckPool>();
builder.Services.AddSingleton<CheckSessionStore>();
builder.Services.AddScoped<Jiten.Api.Services.WordCheck.IWordCheckService, Jiten.Api.Services.WordCheck.WordCheckService>();
builder.Services.AddScoped<Jiten.Api.Services.ReadingCheck.IReadingCheckData, Jiten.Api.Services.ReadingCheck.ReadingCheckData>();
builder.Services.AddScoped<Jiten.Api.Services.ReadingCheck.ReadingCheckWriter>();
builder.Services.AddScoped<Jiten.Api.Services.ReadingCheck.IReadingCheckService, Jiten.Api.Services.ReadingCheck.ReadingCheckService>();
builder.Services.AddScoped<IJitenPlusService, JitenPlusService>();
builder.Services.Configure<Jiten.Core.Services.CardMediaStorageOptions>(
    builder.Configuration.GetSection(Jiten.Core.Services.CardMediaStorageOptions.SectionName));
builder.Services.AddScoped<ICardMediaQuotaService, CardMediaQuotaService>();
builder.Services.AddScoped<ICardMediaWriteService, CardMediaWriteService>();
builder.Services.AddScoped<IExampleSentenceQueryService, ExampleSentenceQueryService>();
builder.Services.AddScoped<IWordMediaLookup, WordMediaLookup>();
builder.Services.AddScoped<Jiten.Api.Services.SiteStatsBuilder>();
builder.Services.AddSingleton<ReadableSentenceListingCache>();
builder.Services.AddScoped<IReadableSentenceSearch, ReadableSentenceSearch>();
builder.Services.AddSingleton<SentenceStatsCache>();
builder.Services.AddScoped<ISentenceStatsService, SentenceStatsService>();
builder.Services.AddScoped<ISentenceUnlockOrder, SentenceUnlockOrder>();
builder.Services.AddScoped<ISentenceTokenService, SentenceTokenService>();
builder.Services.Configure<Jiten.Core.Services.JitenPlusLimitsOptions>(
    builder.Configuration.GetSection(Jiten.Core.Services.JitenPlusLimitsOptions.SectionName));
builder.Services.AddScoped<IUserLimitsService, UserLimitsService>();
builder.Services.AddSingleton<IBillingAlertService, BillingAlertService>();
builder.Services.AddSingleton<IDiscordReportNotifier, DiscordReportNotifier>();
builder.Services.Configure<Jiten.Api.Services.Stripe.StripeOptions>(builder.Configuration.GetSection("Stripe"));
builder.Services.Configure<Jiten.Api.Services.DiscourseOptions>(
    builder.Configuration.GetSection(Jiten.Api.Services.DiscourseOptions.SectionName));
builder.Services.AddHttpClient(Jiten.Api.Services.Forum.ForumDiscussionService.HttpClientName, (sp, client) =>
{
    var forumUrl = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Jiten.Api.Services.DiscourseOptions>>().Value.Url;
    if (Uri.TryCreate(forumUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseAddress)) client.BaseAddress = baseAddress;
    client.Timeout = TimeSpan.FromSeconds(5);
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
}).ConfigurePrimaryHttpMessageHandler(Jiten.Api.Services.Forum.ForumDiscussionService.CreatePrimaryHandler);
builder.Services.AddSingleton<Jiten.Api.Services.Forum.IForumDiscussionService, Jiten.Api.Services.Forum.ForumDiscussionService>();
builder.Services.Configure<Jiten.Api.Services.Legal.LegalDocumentsOptions>(
    builder.Configuration.GetSection(Jiten.Api.Services.Legal.LegalDocumentsOptions.SectionName));
builder.Services.AddSingleton<Jiten.Api.Services.Stripe.IStripeGateway, Jiten.Api.Services.Stripe.StripeGateway>();
builder.Services.AddScoped<Jiten.Api.Services.Stripe.StripeService>();
builder.Services.AddSingleton<IWordFormSiblingCache, WordFormSiblingCache>();
builder.Services.AddSingleton<IDerivationLinkCache, DerivationLinkCache>();
builder.Services.AddSingleton<IWordKanjiCache, WordKanjiCache>();
builder.Services.AddSingleton<IWordComponentCache, WordComponentCache>();
builder.Services.AddSingleton<IWordSetMemberCache, WordSetMemberCache>();
builder.Services.AddSingleton<Jiten.Api.Services.SmartDeck.IWordReferenceCache, Jiten.Api.Services.SmartDeck.WordReferenceCache>();
builder.Services.AddScoped<Jiten.Api.Services.SmartDeck.ISmartDeckBuilder, Jiten.Api.Services.SmartDeck.SmartDeckBuilder>();
builder.Services.AddSingleton<Jiten.Api.Services.SmartDeck.ISmartDeckDirtyService, Jiten.Api.Services.SmartDeck.SmartDeckDirtyService>();
builder.Services.AddSingleton<Jiten.Core.Services.DeckVectorService>();
builder.Services.AddSingleton<Jiten.Core.Services.DescriptionSearchService>(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var logger = sp.GetRequiredService<ILogger<Jiten.Core.Services.DescriptionSearchService>>();
    Jiten.Core.Services.SentenceEmbedder? CreateEmbedder()
    {
        var dir = config[Jiten.Core.Services.SentenceEmbedder.ModelDirConfigKey];
        if (Jiten.Core.Services.SentenceEmbedder.IsAvailable(dir))
            return new Jiten.Core.Services.SentenceEmbedder(dir!, config.GetValue(Jiten.Core.Services.SentenceEmbedder.ThreadsConfigKey, 2));
        logger.LogWarning("Description search disabled: no model at DescriptionEmbeddingModelDir='{Dir}'", dir);
        return null;
    }
    return new Jiten.Core.Services.DescriptionSearchService(sp.GetRequiredService<IDbContextFactory<JitenDbContext>>(), CreateEmbedder, logger);
});
builder.Services.AddScoped<IRoadmapDataLoader, RoadmapDataLoader>();
builder.Services.AddScoped<ICoverageJourneyService, CoverageJourneyService>();
builder.Services.AddScoped<IDeckWordResolver, DeckWordResolver>();
builder.Services.AddScoped<IStudyDeckReviewScope, StudyDeckReviewScope>();
builder.Services.AddScoped<IStudyDeckWordSources, StudyDeckWordSources>();
builder.Services.AddScoped<IFrequencySourceResolver, FrequencySourceResolver>();
builder.Services.AddSingleton(OneTimeNoticeRegistry.Default);
builder.Services.AddScoped<IOneTimeNoticeService, OneTimeNoticeService>();
builder.Services.AddScoped<IStudyDeckMembershipService, StudyDeckMembershipService>();
builder.Services.AddScoped<DeckMetadataService>();
builder.Services.AddScoped<Jiten.Api.Services.MetadataEdits.MetadataTrustService>();
builder.Services.AddScoped<Jiten.Api.Services.MetadataEdits.CharacterNameCheckService>();
builder.Services.AddScoped<Jiten.Api.Services.MetadataEdits.MetadataEditService>();
builder.Services.AddScoped<SubdeckListSeeder>();
builder.Services.AddScoped<FranchiseService>();
builder.Services.AddScoped<FranchiseSuggestionService>();
builder.Services.AddSingleton<FranchiseResponseCache>();
builder.Services.AddScoped<FranchiseSyncRunner>();
builder.Services.AddScoped<SeriesService>();
builder.Services.AddScoped<IProfileAccessService, ProfileAccessService>();
builder.Services.AddSingleton<IProfileCacheService, ProfileCacheService>();
builder.Services.AddSingleton<ProfileGenerationInterceptor>();
builder.Services.ConfigureDbContext<UserDbContext>((sp, options) => options.AddInterceptors(sp.GetRequiredService<ProfileGenerationInterceptor>()),
                                                   ServiceLifetime.Singleton);
builder.Services.AddScoped<MediaGroupService>();
builder.Services.AddScoped<MediaTitleSearchService>();
builder.Services.AddScoped<MediaDuplicateService>();
builder.Services.AddSingleton<IExternalMetadataResolver, ExternalMetadataResolver>();
builder.Services.AddScoped<MediaRequestMetadataService>();
builder.Services.AddScoped<IDeckDownloadService, DeckDownloadService>();
builder.Services.AddSingleton<Jiten.Api.Services.ExternalMediaList.ExternalFetchGate>();
builder.Services.AddScoped<Jiten.Api.Services.ExternalMediaList.IExternalMediaListClient, Jiten.Api.Services.ExternalMediaList.ExternalMediaListClient>();
builder.Services.AddScoped<IDeckImportService, DeckImportService>();
builder.Services.AddScoped<IIndexNowService, IndexNowService>();
builder.Services.AddSingleton<ISrsDebounceService, SrsDebounceService>();
builder.Services.AddSingleton<IStudySessionService, StudySessionService>();
builder.Services.AddSingleton<IPendingCoverageQueue, PendingCoverageQueue>();
builder.Services.AddSingleton<IDeckActivityBuffer, DeckActivityBuffer>();
builder.Services.AddSingleton<ICommunityListActivityBuffer, CommunityListActivityBuffer>();
builder.Services.AddSingleton<IActivityBuffer>(sp => sp.GetRequiredService<IDeckActivityBuffer>());
builder.Services.AddSingleton<IActivityBuffer>(sp => sp.GetRequiredService<ICommunityListActivityBuffer>());
builder.Services.AddSingleton<IPendingEmbeddingQueue, PendingEmbeddingQueue>();
builder.Services.AddSingleton<IUserActivityTracker, UserActivityTracker>();
builder.Services.AddSingleton<IParseThrottleService, ParseThrottleService>();
builder.Services.AddSingleton<IParseVersionProvider, ParseVersionProvider>();
builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
    ConnectionMultiplexer.Connect(sp.GetRequiredService<IConfiguration>().GetConnectionString("Redis")!));
builder.Services.AddScoped<WordReplacementService>();
if (builder.Environment.IsDevelopment() && !builder.Configuration.GetValue<bool>("UseBunnyCdn"))
    builder.Services.AddSingleton<ICdnService, LocalCdnService>();
else
    builder.Services.AddScoped<ICdnService, BunnyCdnService>();
builder.Services.AddScoped<Jiten.Core.Services.RequestActivityService>();
builder.Services.AddScoped<Jiten.Core.Services.NotificationService>();
builder.Services.AddSingleton<StartupReadiness>();
builder.Services.AddHostedService<ParserWarmupService>();
builder.Services.AddHostedService<WordFormSiblingCacheWarmupService>();
builder.Services.AddHostedService<DerivationLinkCacheWarmupService>();
builder.Services.AddHostedService<DeckVectorCacheWarmupService>();
if (!builder.Environment.IsEnvironment("Testing"))
    builder.Services.AddHostedService<ActivityFlushService>();

builder.Services.AddRateLimiter(options =>
{
    RateLimitPartition<string> BuildFixedPartition(HttpContext context)
    {
        if (IsTrustedSsr(context))
            return RateLimitPartition.GetNoLimiter("ssr-internal");

        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var tier = context.User.FindFirst("rate_limit_tier")?.Value ?? "Default";

        if (tier == "Unlimited")
            return RateLimitPartition.GetNoLimiter($"user:{userId}");

        var (bucket, permitLimit) = (userId, tier) switch
        {
            (not null, "Researcher") => ($"user:{userId}", 3000),
            (not null, _) when IsFirstPartyBrowser(context) => ($"user:{userId}", 600),
            (not null, _) => ($"user:{userId}", 300),
            _ when IsTrustedIp(context) => ($"ip:{GetClientIp(context)}", 3000),
            _ => ($"ip:{GetClientIp(context)}", 120)
        };

        return RateLimitPartition.GetSlidingWindowLimiter($"{bucket}:{permitLimit}",
                                                          _ => new SlidingWindowRateLimiterOptions
                                                               {
                                                                   PermitLimit = permitLimit, Window = TimeSpan.FromSeconds(60),
                                                                   SegmentsPerWindow = 6,
                                                                   QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 3,
                                                                   AutoReplenishment = true
                                                               });
    }

    // Enforced in GlobalLimiter alongside unattributed endpoints so both share one unified "fixed" bucket per user/IP.
    options.AddPolicy("fixed", _ => RateLimitPartition.GetNoLimiter("global-fixed"));

    // Separate bucket for the SRS review hot path so fast reviewers don't share quota with vocab/kanji/TTS lookups.
    options.AddPolicy("srs", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var tier = context.User.FindFirst("rate_limit_tier")?.Value ?? "Default";
        if (tier == "Unlimited")
            return RateLimitPartition.GetNoLimiter($"user:{userId}");

        var (bucket, permitLimit) = (userId, tier) switch
        {
            (not null, "Researcher") => ($"user:{userId}", 3000),
            (not null, _) when IsFirstPartyBrowser(context) => ($"user:{userId}", 600),
            (not null, _) => ($"user:{userId}", 300),
            _ => ($"ip:{GetClientIp(context)}", 120)
        };

        return RateLimitPartition.GetSlidingWindowLimiter($"{bucket}:{permitLimit}",
                                                          _ => new SlidingWindowRateLimiterOptions
                                                               {
                                                                   PermitLimit = permitLimit, Window = TimeSpan.FromSeconds(60),
                                                                   SegmentsPerWindow = 6,
                                                                   QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 5,
                                                                   AutoReplenishment = true
                                                               });
    });

    // Home-CLI ingest: a drain posts one request per video at 1.5s intervals, so this only bounds key guessing
    options.AddPolicy("ingest", context =>
        RateLimitPartition.GetFixedWindowLimiter($"ingest:{GetClientIp(context)}",
                                                 _ => new FixedWindowRateLimiterOptions
                                                      {
                                                          PermitLimit = 120, Window = TimeSpan.FromSeconds(60),
                                                          QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                                                          AutoReplenishment = true
                                                      }));

    options.AddPolicy("heavy", context =>
    {
        if (IsTrustedSsr(context))
            return RateLimitPartition.GetNoLimiter("ssr-internal");

        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var tier = context.User.FindFirst("rate_limit_tier")?.Value ?? "Default";

        if (tier == "Unlimited")
            return RateLimitPartition.GetNoLimiter($"user:{userId}");

        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        var permitLimit = tier switch
        {
            "Researcher" => 300,
            _ when userId != null => 45,
            _ when IsTrustedIp(context) => 300,
            _ => 20
        };

        return RateLimitPartition.GetSlidingWindowLimiter($"{partitionKey}:{permitLimit}",
                                                          _ => new SlidingWindowRateLimiterOptions
                                                               {
                                                                   PermitLimit = permitLimit, Window = TimeSpan.FromSeconds(60),
                                                                   SegmentsPerWindow = 6,
                                                                   QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 2,
                                                                   AutoReplenishment = true
                                                               });
    });

    options.AddPolicy("download", context =>
    {
        if (IsTrustedSsr(context))
            return RateLimitPartition.GetNoLimiter("ssr-internal");

        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var tier = context.User.FindFirst("rate_limit_tier")?.Value ?? "Default";

        if (tier == "Unlimited")
            return RateLimitPartition.GetNoLimiter($"user:{userId}");

        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        var permitLimit = tier switch
        {
            "Researcher" => 300,
            _ when userId == null && IsTrustedIp(context) => 300,
            _ => 10
        };

        return RateLimitPartition.GetSlidingWindowLimiter($"{partitionKey}:{permitLimit}",
                                                          _ => new SlidingWindowRateLimiterOptions
                                                               {
                                                                   PermitLimit = permitLimit, Window = TimeSpan.FromSeconds(60),
                                                                   SegmentsPerWindow = 10,
                                                                   QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 2,
                                                                   AutoReplenishment = true
                                                               });
    });

    // Chunked AnkiConnect import sends 2,000 cards/request with 3 client workers (observed up to 145/min).
    // Keep the per-minute ceiling well above normal imports; the concurrency permits below are the real load bound.
    options.AddPolicy("anki-import", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var tier = context.User.FindFirst("rate_limit_tier")?.Value ?? "Default";
        if (tier == "Unlimited")
            return RateLimitPartition.GetNoLimiter($"user:{userId}");

        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";
        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey,
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 300, Window = TimeSpan.FromSeconds(60), SegmentsPerWindow = 6,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    // Single-shot account imports/exports and study-deck import previews, kept separate from the 10/min deck download bucket.
    options.AddPolicy("import-export", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var tier = context.User.FindFirst("rate_limit_tier")?.Value ?? "Default";
        if (tier == "Unlimited")
            return RateLimitPartition.GetNoLimiter($"user:{userId}");

        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";
        var permitLimit = tier == "Researcher" ? 300 : 30;
        return RateLimitPartition.GetSlidingWindowLimiter($"{partitionKey}:{permitLimit}",
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = permitLimit, Window = TimeSpan.FromSeconds(60), SegmentsPerWindow = 6,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 2,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("unknown-words", BuildFixedPartition);

    // Synchronous full-text Sudachi parse + .apkg generation; kept tight even for Researchers.
    options.AddPolicy("custom-deck-parse", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var tier = context.User.FindFirst("rate_limit_tier")?.Value ?? "Default";
        if (tier == "Unlimited")
            return RateLimitPartition.GetNoLimiter($"user:{userId}");

        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";
        return RateLimitPartition.GetFixedWindowLimiter(partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3, Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("report", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";
        return RateLimitPartition.GetFixedWindowLimiter(partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5, Window = TimeSpan.FromMinutes(10),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("user-voice-create", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";
        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey,
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 60, Window = TimeSpan.FromMinutes(10), SegmentsPerWindow = 10,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("difficulty-vote", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";
        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey,
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 35, Window = TimeSpan.FromSeconds(60), SegmentsPerWindow = 6,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("compute", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5, Window = TimeSpan.FromMinutes(5),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("forum-start", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            $"forum-start:{context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? GetClientIp(context)}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10, Window = TimeSpan.FromHours(1), QueueLimit = 0, AutoReplenishment = true
            }));

    // Single media coverage refresh
    options.AddPolicy("coverage-refresh", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.Get(partitionKey, _ => (RateLimiter)new ChainedRateLimiter(
            new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3, Window = TimeSpan.FromSeconds(5),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            }),
            new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30, Window = TimeSpan.FromMinutes(5),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            })));
    });

    options.AddPolicy("journey", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20, Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("sentence-stats", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30, Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("smart-deck-rebuild", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3, Window = TimeSpan.FromHours(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("freq-list-create", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5, Window = TimeSpan.FromMinutes(5),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("card-media-upload", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey,
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 60, Window = TimeSpan.FromSeconds(60), SegmentsPerWindow = 6,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("metadata-edit", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey,
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 40, Window = TimeSpan.FromSeconds(60), SegmentsPerWindow = 6,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("card-media-import", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        // Set above the client's natural pace (4 workers x ~10-13 req/min) so a normal import never
        // 429s; the concurrency permits below are the real load bound.
        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey,
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 60, Window = TimeSpan.FromSeconds(60), SegmentsPerWindow = 6,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("sentence-import", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey,
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 60, Window = TimeSpan.FromSeconds(60), SegmentsPerWindow = 6,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("external-fetch", context =>
    {
        var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3, Window = TimeSpan.FromMinutes(5),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.AddPolicy("auth", context =>
    {
        var partitionKey = $"ip:{GetClientIp(context)}";
        return RateLimitPartition.GetFixedWindowLimiter(partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10, Window = TimeSpan.FromSeconds(60),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 0,
                AutoReplenishment = true
            });
    });

    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var endpoint = context.GetEndpoint();
        if (endpoint is null)
            return RateLimitPartition.GetNoLimiter("non-endpoint");

        var policy = endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        if (policy is null or "fixed")
            return BuildFixedPartition(context);

        if (policy is "card-media-upload" or "card-media-import")
        {
            var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";

            // Batch imports run up to 4 client workers doing mostly sequential-CDN-write idle time;
            // single uploads get their own 3-permit concurrency partition.
            if (policy == "card-media-import")
                return RateLimitPartition.GetConcurrencyLimiter($"import:{partitionKey}",
                    _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = 4, QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 4
                    });

            return RateLimitPartition.GetConcurrencyLimiter(partitionKey,
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = 3, QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 5
                });
        }

        if (policy == "anki-import")
        {
            var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";
            return RateLimitPartition.GetConcurrencyLimiter($"anki-import:{partitionKey}",
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = 3, QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 6
                });
        }

        if (policy == "custom-deck-parse")
        {
            var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";
            return RateLimitPartition.GetConcurrencyLimiter($"parse:{partitionKey}",
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = 1, QueueProcessingOrder = QueueProcessingOrder.OldestFirst, QueueLimit = 1
                });
        }

        if (policy == "unknown-words")
        {
            var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var partitionKey = userId != null ? $"user:{userId}" : $"ip:{GetClientIp(context)}";
            return RateLimitPartition.GetConcurrencyLimiter($"unknown-words:{partitionKey}",
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = 1, QueueProcessingOrder = QueueProcessingOrder.NewestFirst, QueueLimit = 1
                });
        }

        return RateLimitPartition.GetNoLimiter("policy-covered");
    });

    options.OnRejected = async (context, token) =>
    {
        var policy = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName ?? "fixed";
        var partition = context.HttpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier) != null ? "user" : "ip";
        RateLimitTelemetry.Rejected.Add(1, new KeyValuePair<string, object?>("policy", policy),
                                        new KeyValuePair<string, object?>("partition", partition));

        var origin = context.HttpContext.Request.Headers.Origin.FirstOrDefault();
        if (!string.IsNullOrEmpty(origin))
        {
            if (origin.StartsWith("http://localhost:") ||
                origin.StartsWith("https://localhost:") ||
                origin == "https://jiten.moe" ||
                origin == "https://kizuna-texthooker-ui.fly.dev" ||
                origin == "https://kizuna-texthooker-ui.app" ||
                origin == "https://asbplayer-jiten.pages.dev" ||
                IsBrowserExtensionOrigin(origin))
            {
                context.HttpContext.Response.Headers.Append("Access-Control-Allow-Origin", origin);

                if (!context.HttpContext.Response.Headers.ContainsKey("Access-Control-Expose-Headers"))
                    context.HttpContext.Response.Headers.Append("Access-Control-Expose-Headers", "Retry-After");
            }
        }

        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(NumberFormatInfo.InvariantInfo);
        }

        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType = "text/plain";
        await context.HttpContext.Response.WriteAsync("Too many requests. Please try again later.", token);
    };
});

builder.Services.AddResponseCaching();
builder.Services.AddMemoryCache();

var allowPrivateNetworkOrigins = builder.Environment.IsDevelopment();

static bool IsPrivateNetworkOrigin(string origin)
{
    if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || !IPAddress.TryParse(uri.Host, out var ip))
        return false;

    var octets = ip.GetAddressBytes();
    if (octets.Length != 4)
        return false;

    return octets[0] == 10
           || (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31)
           || (octets[0] == 192 && octets[1] == 168);
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowSpecificOrigin", policy =>
    {
        policy
            .SetIsOriginAllowed(origin =>
            {
                if (origin is null)
                    return false;

                if (origin.StartsWith("http://localhost:") ||
                    origin.StartsWith("https://localhost:"))
                {
                    return true;
                }

                if (allowPrivateNetworkOrigins && IsPrivateNetworkOrigin(origin))
                    return true;

                if (IsBrowserExtensionOrigin(origin))
                    return true;

                return origin == "https://jiten.moe" ||
                       origin == "https://kizuna-texthooker-ui.fly.dev" ||
                       origin == "https://kizuna-texthooker-ui.app" ||
                       origin == "https://asbplayer-jiten.pages.dev";
            })
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders("Retry-After", Jiten.Api.Controllers.StudyController.OverviewVersionHeader,
                                 Jiten.Api.Controllers.StudyController.HiddenStudyDecksHeader,
                                 Jiten.Api.Controllers.TtsController.FallbackHeader, "Content-Disposition")
            // Chromium caps preflight caching at 2 hours; origin or header changes take up to this long to reach cached clients.
            .SetPreflightMaxAge(TimeSpan.FromHours(2));
    });
});

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
});

// Hangfire jobs
builder.Services.AddScoped<ParseJob>();
builder.Services.AddScoped<WebNovelImportJob>();
builder.Services.AddScoped<WebNovelFetchJob>();
builder.Services.AddScoped<WebNovelSyncSweepJob>();
builder.Services.AddScoped<YouTubeImportJob>();
builder.Services.AddScoped<YouTubeFetchJob>();
builder.Services.AddScoped<YouTubeSyncSweepJob>();
builder.Services.AddScoped<JimakuSyncJob>();
builder.Services.AddScoped<ReparseJob>();
builder.Services.AddScoped<ComputationJob>();
builder.Services.AddScoped<SpeechBulkTopUpJob>();
builder.Services.AddScoped<SpeechSampleJob>();
builder.Services.AddScoped<UserVoiceRecordPurgeJob>();
builder.Services.AddScoped<TranscriptionSweepJob>();
builder.Services.AddScoped<UserVoiceFileDeletionJob>();
builder.Services.AddScoped<SrsRecomputeJob>();
builder.Services.AddScoped<FsrsModelMigrationJob>();
builder.Services.AddScoped<FsrsAutoOptimiseJob>();
builder.Services.AddScoped<LapseRecountJob>();
builder.Services.AddScoped<ReviewRollupJob>();
builder.Services.AddScoped<DifficultyAdjustmentJob>();
builder.Services.AddScoped<PopularityScoreJob>();
builder.Services.AddScoped<SiteStatsJob>();
builder.Services.AddScoped<RecomputeVectorsJob>();
builder.Services.AddScoped<RebuildFranchiseDfJob>();
builder.Services.AddScoped<DescriptionEmbeddingJob>();
builder.Services.AddScoped<StripeReconcileJob>();
builder.Services.AddScoped<RenewalReminderJob>();
builder.Services.AddScoped<DecrementPromoCreditsJob>();
builder.Services.AddScoped<FrequencyListJob>();
builder.Services.AddScoped<RoadmapJob>();

builder.Services.AddHangfire(configuration =>
                                 configuration.SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                                              .UseSimpleAssemblyNameTypeSerializer()
                                              .UseRecommendedSerializerSettings()
                                              .UsePostgreSqlStorage((options) =>
                                                                        options.UseNpgsqlConnection(() => builder.Configuration
                                                                            .GetConnectionString("JitenDatabase"))));

// Configure Hangfire global settings for long-running jobs
GlobalJobFilters.Filters.Add(new AutomaticRetryAttribute { Attempts = 3 });
GlobalJobFilters.Filters.Add(new HangfireActivityFilter());

// Hangfire servers
// Fetchers only have 1 worker to respect rate limits
builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "AnilistServer";
    options.Queues = ["anilist"];
    options.WorkerCount = 1;
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "TmdbServer";
    options.Queues = ["tmdb"];
    options.WorkerCount = 1;
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "VndbServer";
    options.Queues = ["vndb"];
    options.WorkerCount = 1;
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "GoogleBooksServer";
    options.Queues = ["books"];
    options.WorkerCount = 1;
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "IgdbServer";
    options.Queues = ["igdb"];
    options.WorkerCount = 1;
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "JikanServer";
    options.Queues = ["jikan"];
    options.WorkerCount = 1;
});


foreach (var site in WebNovelProviders.Sites)
{
    builder.Services.AddHangfireServer((options) =>
    {
        options.ServerName = $"WebNovelServer-{site.Key}";
        options.Queues = [WebNovelQueues.For(site, WebNovelQueueKind.Fetch)];
        options.WorkerCount = 1;
        // A large novel can take hours
        options.ShutdownTimeout = TimeSpan.FromHours(3);
        options.StopTimeout = TimeSpan.FromHours(3);
    });

    builder.Services.AddHangfireServer((options) =>
    {
        options.ServerName = $"WebNovelMetadataServer-{site.Key}";
        options.Queues = [WebNovelQueues.For(site, WebNovelQueueKind.Metadata)];
        options.WorkerCount = 1;
    });
}

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "JimakuServer";
    options.Queues = [JimakuQueues.Sync];
    options.WorkerCount = 1;
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "YouTubeFetchServer";
    options.Queues = [YouTubeQueues.Fetch];
    options.WorkerCount = 1;
    // Enumerating and draining a large channel runs for hours
    options.ShutdownTimeout = TimeSpan.FromHours(3);
    options.StopTimeout = TimeSpan.FromHours(3);
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "CoverageServer";
    options.Queues = [CoverageQueues.Incremental];
    options.WorkerCount = 4;
});

// Single worker: a full recompute scans all of DeckWords, so concurrent runs thrash the shared
// buffer pool and slow every other query rather than finishing any sooner.
builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "CoverageFullServer";
    options.Queues = [CoverageQueues.Full];
    options.WorkerCount = 1;
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "StatsServer";
    options.Queues = ["stats"];
    options.WorkerCount = 5;
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "ParseServer";
    options.Queues = ["parse"];
    options.WorkerCount = Math.Max(1, Environment.ProcessorCount / 4);
    options.ShutdownTimeout = TimeSpan.FromMinutes(30);
    options.StopTimeout = TimeSpan.FromMinutes(30);
});

// Separate server so an admin "reparse all" cannot take every parse worker and Sudachi slot.
builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "ReparseServer";
    options.Queues = ["reparse"];
    options.WorkerCount = builder.Configuration.GetValue("Hangfire:ReparseWorkers", 2);
    options.ShutdownTimeout = TimeSpan.FromMinutes(30);
    options.StopTimeout = TimeSpan.FromMinutes(30);
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "ReviewRollupServer";
    options.Queues = [ReviewRollupJob.Queue];
    options.WorkerCount = 1;
});

builder.Services.AddHangfireServer((options) =>
{
    options.ServerName = "DefaultServer";
    options.Queues = ["default"];
    options.WorkerCount = Math.Max(1, Environment.ProcessorCount / 4);
    options.ShutdownTimeout = TimeSpan.FromMinutes(30);
    options.StopTimeout = TimeSpan.FromMinutes(30);
});


builder.Services.Configure<FormOptions>(options => { options.ValueCountLimit = 65_536; });

var app = builder.Build();

if (!app.Environment.IsEnvironment("Testing"))
{
    FsrsVersions.ConfigureUnoptimised(app.Configuration.GetValue("Fsrs:UnoptimisedVersion", 7) == 6 ? FsrsVersion.V6 : FsrsVersion.V7);

    using var scope = app.Services.CreateScope();

    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    foreach (var roleName in Enum.GetNames(typeof(UserRole)))
    {
        if (!await roleManager.RoleExistsAsync(roleName))
        {
            await roleManager.CreateAsync(new IdentityRole(roleName));
        }
    }

    var recurringJobs = scope.ServiceProvider.GetRequiredService<IRecurringJobManager>();
    recurringJobs.AddOrUpdate<ComputationJob>(
                                              "updateCoverage",
                                              job => job.DailyUserCoverage(),
                                              Cron.Daily());

    recurringJobs.AddOrUpdate<DifficultyAdjustmentJob>(
        "difficulty-adjustment",
        job => job.ComputeAllAdjustments(),
        "0 */6 * * *");

    recurringJobs.AddOrUpdate<ComputationJob>(
        "coverage-sweep",
        job => job.SweepPendingCoverageDecks(),
        "*/15 * * * *");

    recurringJobs.AddOrUpdate<ReviewRollupJob>(
        "review-rollup-sweep",
        job => job.RebuildDirty(),
        "*/15 * * * *");

    recurringJobs.AddOrUpdate<RecomputeVectorsJob>(
        "recompute-deck-vectors",
        job => job.Recompute(),
        Cron.Daily(4));

    recurringJobs.AddOrUpdate<SmartDeckJob>(
        "smart-deck-nightly",
        job => job.NightlySweep(),
        Cron.Daily(3));

    recurringJobs.AddOrUpdate<RecomputeVectorsJob>(
        "embed-pending-decks",
        job => job.EmbedPending(),
        "*/30 * * * *");

    recurringJobs.AddOrUpdate<DescriptionEmbeddingJob>(
        "sync-description-embeddings",
        job => job.Sync(CancellationToken.None),
        Cron.Hourly(20));

    recurringJobs.AddOrUpdate<WebNovelSyncSweepJob>(
        "webnovel-sync-sweep",
        job => job.Sweep(),
        Cron.Daily(5));

    recurringJobs.AddOrUpdate<YouTubeSyncSweepJob>(
        "youtube-sync-sweep",
        job => job.Sweep(),
        Cron.Daily(4));

    recurringJobs.AddOrUpdate<JimakuSyncJob>(
        "jimaku-sync-sweep",
        job => job.Sweep(),
        Cron.Daily(3));

    recurringJobs.AddOrUpdate<YouTubeImportJob>(
        "youtube-import-fetched",
        job => job.ImportAllFetched(),
        Cron.Hourly(40));

    recurringJobs.AddOrUpdate<StripeReconcileJob>(
        "stripe-reconcile",
        job => job.Reconcile(),
        Cron.Daily(6));

    recurringJobs.AddOrUpdate<RenewalReminderJob>(
        "renewal-reminder",
        job => job.Run(),
        Cron.Daily(7));

    recurringJobs.AddOrUpdate<DecrementPromoCreditsJob>(
        "promo-credits-decrement",
        job => job.Run(),
        Cron.Daily(1));

    recurringJobs.AddOrUpdate<FrequencyListJob>(
        "freq-list-transient-cleanup",
        job => job.CleanupTransientLists(),
        Cron.Daily(3));

    recurringJobs.AddOrUpdate<SequenceMonitorJob>(
        "sequence-monitor",
        job => job.CheckSequences(),
        Cron.Daily(5));

    recurringJobs.AddOrUpdate<PopularityScoreJob>(
        "popularity-score",
        job => job.RecomputeAll(),
        "30 */6 * * *");

    recurringJobs.AddOrUpdate<SiteStatsJob>(
        "site-stats-snapshot",
        job => job.Snapshot(),
        Cron.Daily(2));

    recurringJobs.AddOrUpdate<FsrsAutoOptimiseJob>(
        "fsrs-auto-optimise",
        job => job.Run(),
        "0 9 * * *");

    recurringJobs.AddOrUpdate<SpeechBulkTopUpJob>(
        "speech-bulk-top-up",
        job => job.Run(),
        "*/5 * * * *");

    recurringJobs.AddOrUpdate<SpeechSampleJob>(
        "speech-samples",
        job => job.Run(),
        "*/5 * * * *");

    recurringJobs.AddOrUpdate<TranscriptionSweepJob>(
        "transcription-sweep",
        job => job.Run(),
        "* * * * *");

    recurringJobs.AddOrUpdate<UserVoiceRecordPurgeJob>(
        "user-voice-record-purge",
        job => job.Run(),
        "30 4 * * *");

    recurringJobs.AddOrUpdate<RefreshTokenCleanupJob>(
        "refresh-token-cleanup",
        job => job.Run(),
        "45 4 * * *");

    recurringJobs.AddOrUpdate<SiteStatsJob>(
        "site-stats-words-for-coverage",
        job => job.WordsForCoverage(),
        Cron.Weekly(DayOfWeek.Sunday, 2, 30));

    recurringJobs.AddOrUpdate<RebuildFranchiseDfJob>(
        "rebuild-franchise-df",
        job => job.RebuildAsync(CancellationToken.None),
        Cron.Daily(5, 30));

    var backgroundJobs = scope.ServiceProvider.GetRequiredService<IBackgroundJobClient>();
    backgroundJobs.Enqueue<FsrsModelMigrationJob>(job => job.Run());
    if (!Jiten.Parser.NameDiscovery.FranchiseSpanDfCache.Default.IsAvailable
        && Jiten.Parser.NameDiscovery.FranchiseSpanDfCache.ResolveWritePath(app.Configuration) != null)
    {
        backgroundJobs.Enqueue<RebuildFranchiseDfJob>(job => job.RebuildAsync(CancellationToken.None));
    }
}

app.UseResponseCompression();

app.UseForwardedHeaders(new ForwardedHeadersOptions
                        {
                            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                            KnownNetworks =
                            {
                                new IPNetwork(IPAddress.Parse("10.0.0.0"), 8),
                                new IPNetwork(IPAddress.Parse("172.16.0.0"), 12),
                                new IPNetwork(IPAddress.Parse("192.168.0.0"), 16)
                            },
                            KnownProxies = { IPAddress.Parse("10.0.4.2") }, RequireHeaderSymmetry = false, ForwardLimit = 1
                        });

// Security headers middleware
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
    await next();
});

app.UseMiddleware<ServerTimingMiddleware>();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "API V1");
    c.RoutePrefix = "";
});

app.UseRouting();
app.UseRequestDecompressionForOptedInEndpoints();

app.UseCors("AllowSpecificOrigin");

app.UseAuthentication();

// Rate limiting is IP-partitioned; the integration test suite drives many auth-policy endpoints from a
// single loopback IP, so skip the limiter under the Testing environment (matches other Testing guards).
if (!app.Environment.IsEnvironment("Testing"))
{
    app.UseRateLimiter();
}

app.UseResponseCaching();

app.UseStaticFiles();

bool.TryParse(app.Configuration["UseBunnyCdn"], out var useBunnyCdn);
if (useBunnyCdn)
{
    //
}
else
{
    app.UseStaticFiles(new StaticFileOptions
                       {
                           FileProvider =
                               new PhysicalFileProvider(app.Configuration["StaticFilesPath"] ??
                                                        throw new Exception("Please set the StaticFilesPath in appsettings.json")),
                           RequestPath = "/static"
                       });
}

if (!app.Environment.IsEnvironment("Testing"))
{
    app.UseHangfireDashboard("/hangfire", new DashboardOptions() { Authorization = [new HangfireAuthorizationFilter(app.Configuration)] });
    app.MapHangfireDashboard();
}

app.MapSwagger();
if (enableOtlpExporter)
{
    app.UseRequestLogging();
}

app.UseAuthorization();
app.MapControllers();
var gateHealthOnWarmup = !app.Environment.IsEnvironment("Testing");
app.MapGet("/health", (StartupReadiness readiness) =>
    !gateHealthOnWarmup || readiness.IsReady
        ? Results.Ok("healthy")
        : Results.Json(new { status = "warming", pending = readiness.Pending }, statusCode: StatusCodes.Status503ServiceUnavailable))
   .DisableRateLimiting();

app.Run();

static string GetClientIp(HttpContext context) => ClientIp.Resolve(context);

public partial class Program;
