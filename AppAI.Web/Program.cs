using App.BL;
using App.BL.Document;
using APP.Framework;
using AppAI.Web.Auth;
using AppAI.Web.Endpoints;
using AppAI.Web.Hubs;
using AppAI.Web.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NLog;
using NLog.Web;
using SD.LLBLGen.Pro.ORMSupportClasses;
using AppAI.Web.Mcp;
using APP.OAuth;

// A Windows Service starts in System32; keep relative paths resolving against the app folder.
if (Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
    Directory.SetCurrentDirectory(AppContext.BaseDirectory);

// Log folder for NLog targets that use ${gdc:item=AppLogDir}; defaults to <app folder>\logs.
GlobalDiagnosticsContext.Set("AppLogDir", Path.Combine(AppPaths.DataRoot, "logs"));

// Early NLog init for startup logging
var logger = LogManager.Setup().LoadConfigurationFromAppSettings().GetCurrentClassLogger();
logger.Info("AppAI.Web starting — {0}", DateTime.UtcNow);

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Windows Service hosting (no effect when run from a console or in development).
    builder.Host.UseWindowsService(options => options.ServiceName = "AppAI");

    // Packaged installs keep settings outside the program folder so an upgrade never overwrites them.
    // Environment variables and command-line arguments still win over the file.
    var externalConfigDir = Environment.GetEnvironmentVariable("APPAI_CONFIG_DIR");
    if (!string.IsNullOrWhiteSpace(externalConfigDir))
    {
        builder.Configuration.AddJsonFile(Path.Combine(externalConfigDir, "appai.settings.json"), optional: true, reloadOnChange: false);
        builder.Configuration.AddEnvironmentVariables();
        builder.Configuration.AddCommandLine(args);
    }

    // Values written as "dpapi:..." by appai.ps1 are opened here, so the rest of the app sees plain settings.
    var protectedSettings = ConfigProtector.UnprotectAll(
        builder.Configuration.AsEnumerable().Where(kv => kv.Value != null)!);
    if (protectedSettings.Count > 0)
        builder.Configuration.AddInMemoryCollection(protectedSettings!);

    // Fail at startup, with one message, when a setting the app cannot run without is missing.
    if (!builder.Environment.IsDevelopment())
    {
        var configProblems = StartupConfigValidator.FindProblems(key => builder.Configuration[key]);
        if (configProblems.Count > 0)
            throw new InvalidOperationException("AppAI cannot start; fix the configuration:"
                + Environment.NewLine + string.Join(Environment.NewLine, configProblems.Select(p => " - " + p)));
    }

    // ── Logging ───────────────────────────────────────────────────────────────
    builder.Logging.ClearProviders();
    builder.Host.UseNLog();

    // Large uploads (JSON/Excel import ~50MB+). appsettings Kestrel:Limits is the source of truth;
    // FormOptions must be raised separately or multipart is still capped at the 128MB default.
    const long maxUploadBytes = 2L * 1024 * 1024 * 1024;
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.Limits.MaxRequestBodySize = maxUploadBytes;
    });
    builder.Services.Configure<FormOptions>(options =>
    {
        options.MultipartBodyLengthLimit = maxUploadBytes;
        options.ValueLengthLimit = int.MaxValue;
        options.MultipartHeadersLengthLimit = int.MaxValue;
    });

    // ── Controllers (Newtonsoft.Json matching legacy PascalCase + NullValueHandling.Include) ──
    // DefaultContractResolver preserves C# PascalCase property names in JSON output,
    // matching the old ASP.NET Web API 2 behavior that all client-side code was written for.
    // Without this, AddNewtonsoftJson defaults to CamelCasePropertyNamesContractResolver,
    // which breaks every client-side check like IsLoginFailed, SessionId, DictEnumApp, etc.
    builder.Services.AddControllers()
        .AddNewtonsoftJson(options =>
        {
            options.SerializerSettings.ContractResolver = new Newtonsoft.Json.Serialization.DefaultContractResolver();
            options.SerializerSettings.NullValueHandling = Newtonsoft.Json.NullValueHandling.Include;
            options.SerializerSettings.DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Include;
        });

    // ── SignalR ───────────────────────────────────────────────────────────────
    builder.Services.AddSignalR();

    // ── CORS ──────────────────────────────────────────────────────────────────
    var allowedOrigins = builder.Configuration["CorsAllowedOrigins"] ?? string.Empty;
    // Dev SPA (for example localhost:3000) calls the API host shown on the editor (localhost:52740).
    // That call is cross-origin, so the browser needs CORS. Production stays on the configured list.
    var enableDevCors = builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(allowedOrigins);
    if (!string.IsNullOrWhiteSpace(allowedOrigins) || enableDevCors)
    {
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("AppAiCors", policy =>
            {
                if (enableDevCors)
                    policy.SetIsOriginAllowed(_ => true);
                else
                    policy.WithOrigins(allowedOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries));
                policy.AllowAnyHeader()
                      .WithMethods("GET", "POST", "PUT", "DELETE", "OPTIONS")
                      .AllowCredentials();
            });
        });
    }

    // ── Print engine ─────────────────────────────────────────────────────────
    builder.Services.AddMemoryCache();
    builder.Services.AddSingleton<AppAI.Web.Services.PrintTokenService>();
    builder.Services.AddSingleton<AppAI.Web.Services.AgentUiRenderTokenService>();

    // ── Session ───────────────────────────────────────────────────────────────
    // Production: swap AddDistributedMemoryCache → AddStackExchangeRedisCache
    builder.Services.AddDistributedMemoryCache();
    builder.Services.AddSession(options =>
    {
        options.IdleTimeout = TimeSpan.FromMinutes(2880);
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
    });

    // ── Auth ──────────────────────────────────────────────────────────────────
    // Session-token auth (legacy) is enforced via SessionValidationFilter on each action.
    // Cookie auth registration is additive — required by Sustainsys.Saml2.
    builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
        .AddCookie();

    builder.Services.AddHttpContextAccessor();

    // SessionValidationFilter replaces SecureBaseWebApiController.Initialize()
    builder.Services.AddScoped<SessionValidationFilter>();

    // IAppClientContext — scoped per-request context (Phase 5: delegates to ServerContext.Instance)
    builder.Services.AddScoped<IAppClientContext, HttpAppClientContext>();

    // IOcrService — LLM-vision OCR (replaces Tesseract; Phase 6)
    builder.Services.AddHttpClient();
    builder.Services.AddScoped<WorkflowRuntimeRunStartService>();
    builder.Services.AddScoped<WorkflowSchedulerLeaseService>();
    builder.Services.AddScoped<WorkflowSchedulerJobService>();
    builder.Services.AddHostedService<WorkflowSchedulerHostedService>();
    builder.Services.AddScoped<IOcrService, LLMOcrService>();
    builder.Services.AddScoped<IPdfTechPackExtractor, PdfTechPackExtractor>();

    // ISpeechToTextService — Whisper STT for agent microphone input
    builder.Services.AddScoped<ISpeechToTextService, WhisperSpeechToTextService>();

    // IAiActionService — Generic AI Action Engine (skill-driven, multi-modal)
    builder.Services.AddScoped<IAiActionService, AiActionService>();

    builder.Services.AddScoped<PlmUnitContext>();
    builder.Services.AddScoped<PlmUnitConversionFilter>();

    // Exception filters (replaces WebApiConfig filter registration)
    // SuppressImplicitRequiredAttributeForNonNullableReferenceTypes restores old Web API 2 behaviour:
    // non-nullable reference properties in DTOs are NOT implicitly [Required].
    // These DTOs predate nullable reference types and have no [Required] annotations.
    builder.Services.AddControllers(options =>
    {
        options.Filters.Add<CustomExceptionFilter>();
        options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
    });

    // Health checks — SQL Server probe on AppMasterDB
    var masterConnStr = builder.Configuration.GetConnectionString("AppMasterDBConnectionString") ?? string.Empty;
    builder.Services.AddHealthChecks()
        .AddSqlServer(
            connectionString: masterConnStr,
            name: "appmasterdb",
            failureStatus: HealthStatus.Degraded,
            tags: ["db", "sql"]);


    // ── HTTP request logging (Development only) ───────────────────────────────
    if (builder.Environment.IsDevelopment())
    {
        builder.Services.AddHttpLogging(logging =>
        {
            logging.LoggingFields = Microsoft.AspNetCore.HttpLogging.HttpLoggingFields.RequestPath
                | Microsoft.AspNetCore.HttpLogging.HttpLoggingFields.RequestMethod
                | Microsoft.AspNetCore.HttpLogging.HttpLoggingFields.RequestHeaders
                | Microsoft.AspNetCore.HttpLogging.HttpLoggingFields.ResponseStatusCode;
        });
    }

    // ── McpGateway (always on) ──
    builder.Services.AddMcpGateway(builder.Configuration);

    // Agent memory extraction (L2 facts / L3 episodes). AgentMemory:Mode is Off unless configured.
    builder.Services.AddHostedService<AppAI.Web.Services.MemoryExtractionService>();

    // ── OAuth server for MCP clients (off unless OAuth:Enabled; see Document/mcp/mcp-oauth-plan.md) ──
    builder.Services.AddSingleton<APP.OAuth.IOAuthIdentityBridge, AppAI.Web.Services.OAuthIdentityBridge>();
    builder.Services.AddAppOAuth(builder.Configuration, masterConnStr, builder.Environment.IsDevelopment());

    // ── Build ─────────────────────────────────────────────────────────────────
    var app = builder.Build();
    MigrationStartup.Register(app);

    // Development only: bare root → /appai/health so the host status is visible at localhost:<port>/
    // (the React dev server runs separately). Installed copies serve the React app at / instead,
    // through the index.html fallback below; the status stays at /appai/health.
    if (app.Environment.IsDevelopment())
        app.MapGet("/", () => Results.Redirect("/appai/health")).ExcludeFromDescription();

    // Match the /appai path prefix used by the old IIS deployment and React proxy.
    // UseRouting MUST be called explicitly here — if omitted, ASP.NET Core auto-inserts it
    // before UsePathBase, so the router sees "/appai/health" instead of "/health".
    // OpenAPI documents and Try it out use host-root /openapi-doc and /webapi (no /appai).
    // OAuth discovery (/.well-known/...) is requested at the host root by MCP clients, so it is rewritten too.
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/openapi-doc") || path.StartsWithSegments("/webapi")
            || path.StartsWithSegments("/.well-known"))
            context.Request.Path = new PathString("/appai") + path;
        await next();
    });
    app.UsePathBase("/appai");
    app.UseRouting();

    // Correlation ID propagation (populates NLog MDLC for every request)
    app.UseMcpGatewayEarly();
    app.UseAppOAuthAgentTokens();

    // ── One-time startup calls (replacing Global.asax Application_Start) ──────
    // Wire IHttpContextAccessor into the legacy static ServerContext, then initialise
    // the identity providers — mirrors Global.asax Application_Start in the old host.
    var httpContextAccessor = app.Services.GetRequiredService<IHttpContextAccessor>();
    ServerContext.SetHttpContextAccessor(httpContextAccessor);
    ServerContext.Instance.InitializeHttpClient(new APP.Framework.Communication.HttpClientIdentityProvider(httpContextAccessor));
    ServerContext.Instance.InitializeWindowsClient(new WindowClientIdentityProvider());

    // Bridge ConfigurationManager.AppSettings → IConfiguration for APP.BL / APP.Framework on .NET 10
    AppConfig.SetConfiguration(app.Configuration);

    // The entity mappings point at one database name: AppMasterDB for hosted installs, the name in the
    // connection string for a single-database (self-hosted) install. Must run before the first query.
    App.BL.MasterDbBootstrapBL.ApplyMasterCatalogName();

    // LLBLGen 5.x — register SqlClient DbProviderFactory and master connection string.
    // On .NET Core the provider factory is no longer auto-discovered from machine.config;
    // it must be registered explicitly, otherwise ObtainDbProviderFactoryInfo throws.
    RuntimeConfiguration.AddConnectionString(
        APP.LBL.DatabaseSpecific.DataAccessAdapter.ConnectionStringKeyName,
        masterConnStr);
    RuntimeConfiguration.ConfigureDQE<SD.LLBLGen.Pro.DQE.SqlServer.SQLServerDQEConfiguration>(
        c => c.AddDbProviderFactory(typeof(System.Data.SqlClient.SqlClientFactory), "System.Data.SqlClient"));

    // LLBLGen 5.x — mark saved entities as fetched (required for change tracking)
    EntityBase2.MarkSavedEntitiesAsFetched = true;

    // `--bootstrap`: build the database and exit without starting the web host.
    if (BootstrapCli.IsBootstrapRequest(args))
    {
        Environment.ExitCode = BootstrapCli.Run(args);
        return;
    }
    // `--rotate-key [--dry-run]`: re-encrypt stored secrets under a new key and exit.
    if (KeyRotationCli.IsRotateRequest(args))
    {
        Environment.ExitCode = KeyRotationCli.Run(args);
        return;
    }
    // `--diagnose`: report program version, SQL connectivity and schema state, then exit.
    if (DiagnoseCli.IsDiagnoseRequest(args))
    {
        Environment.ExitCode = DiagnoseCli.Run();
        return;
    }
    // A packaged (single-database) install must not run against a database of another version.
    if (!app.Environment.IsDevelopment())
        SchemaStartupGuard.Verify();

    // GemBox licenses — read from config (moved from hardcoded Global.asax values).
    // Placeholders like SET_VIA_ENVIRONMENT are not valid keys; fall back to free limited mode.
    static string GemBoxKey(IConfiguration cfg, string path) =>
        NormalizeGemBoxKey(cfg[path]);
    static string NormalizeGemBoxKey(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "FREE-LIMITED-KEY";
        var k = raw.Trim();
        if (string.Equals(k, "SET_VIA_ENVIRONMENT", StringComparison.OrdinalIgnoreCase)
            || string.Equals(k, "FREE-LIMITED-KEY", StringComparison.OrdinalIgnoreCase))
            return "FREE-LIMITED-KEY";
        return k;
    }
    GemBox.Document.ComponentInfo.SetLicense(GemBoxKey(app.Configuration, "GemBox:DocumentLicense"));
    GemBox.Spreadsheet.SpreadsheetInfo.SetLicense(GemBoxKey(app.Configuration, "GemBox:SpreadsheetLicense"));
    GemBox.Pdf.ComponentInfo.SetLicense(GemBoxKey(app.Configuration, "GemBox:PdfLicense"));

    // ── Middleware pipeline ───────────────────────────────────────────────────
    // HSTS — only in production (not dev where self-signed certs are common)
    if (!app.Environment.IsDevelopment())
        app.UseHsts();
    else
        app.UseHttpLogging();

    if (!string.IsNullOrWhiteSpace(allowedOrigins) || enableDevCors)
        app.UseCors("AppAiCors");

    // OPTIONS pre-flight response (replaces Application_EndRequest)
    app.Use(async (context, next) =>
    {
        if (context.Request.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = 200;
            return;
        }
        await next();
    });

    app.UseSession();
    app.UseStaticFiles();
    var fileRepository = AppPaths.FileRepository;
    Directory.CreateDirectory(fileRepository);
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(fileRepository),
        RequestPath = "/FileRepository"
    });
    app.UseAuthentication();
    app.UseAuthorization();

    // ── McpGateway routes ──
    app.UseMcpGateway();

    // ── Route registration ────────────────────────────────────────────────────
    app.MapControllers();
    app.MapAppOAuthDiscovery();   // protected-resource metadata; no-op unless OAuth:Enabled
    app.MapAppOAuthEndpoints();   // /oauth/authorize, /oauth/token, /oauth/register; no-op unless OAuth:Enabled
    app.MapHub<AppBuilderAgentHub>("/signalr/apphub");

    // Health endpoint — /health returns JSON with db probe status
    app.MapHealthChecks("/health", new HealthCheckOptions
    {
        ResponseWriter = async (context, report) =>
        {
            context.Response.ContentType = "application/json";
            var result = System.Text.Json.JsonSerializer.Serialize(new
            {
                status = report.Status.ToString(),
                version = DiagnoseCli.ProgramVersion(),
                checks = report.Entries.Select(e => new
                {
                    name = e.Key,
                    status = e.Value.Status.ToString(),
                    description = e.Value.Description
                })
            });
            await context.Response.WriteAsync(result);
        }
    }).AllowAnonymous();

    // Minimal API endpoints replacing .ashx / .aspx handlers
    LegacyEndpoints.Map(app);
    AiActionEndpoints.Map(app);

    // React SPA fallback (build output in wwwroot/)
    app.MapFallbackToFile("index.html");

    // Kick off schema cache warm-up immediately so the first user request
    // doesn't block for 2 minutes on a synchronous schema read.
    AppCacheManagerBL.StartCache();

    // Workflow Config Agent → Run Now (scoped JobService; identity from ServerContext).
    App.BL.WorkflowScheduler.WorkflowScheduleJobBL.ProcessStartedUtc =
        AppAI.Web.Services.WorkflowRuntimeRunStartService.ProcessStartedUtc;
    App.BL.WorkflowScheduler.WorkflowScheduleAgentBridge.RunNowAsync = async (jobId, ct) =>
    {
        using var scope = app.Services.CreateScope();
        var jobService = scope.ServiceProvider.GetRequiredService<AppAI.Web.Services.WorkflowSchedulerJobService>();
        if (APP.Framework.ServerContext.Instance.CurrnetClientIdentity is not APP.Components.Dto.AppClientIdentity identity)
            throw new InvalidOperationException("An authenticated tenant session is required for Run Now.");
        return await jobService.RunNowAsync(jobId, identity, ct).ConfigureAwait(false);
    };

    app.Run();
}
catch (Exception ex)
{
    logger.Fatal(ex, "AppAI.Web failed to start");
    throw;
}
finally
{
    LogManager.Shutdown();
}
