using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Middleware;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Core.Clients;
using CaratFlow.Api.Core.Clients.Cli;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Summary;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using NLog;
using NLog.Web;

var logger = LogManager.Setup().LoadConfigurationFromAppSettings().GetCurrentClassLogger();

try
{
    // Dapper snake_case -> PascalCase mapping. BEFORE the admin commands: they read control.client too (a positional
    // record such as ClientDbRow(Id, Code, DbName) only maps db_name with this on; `migrate clients` failed without it).
    DefaultTypeMap.MatchNamesWithUnderscores = true;
    DapperTypeHandlers.Register();

    // Admin commands (migrate control | migrate clients | client create) run instead of the web API.
    // Environment.ExitCode + plain return: top-level statements cannot return a value from one branch only.
    if (CliArgs.IsCliInvocation(args))
    {
        Environment.ExitCode = await CaratFlowCli.RunAsync(args);
        return;
    }

    var builder = WebApplication.CreateBuilder(args);

    // 1. NLog
    builder.Logging.ClearProviders();
    builder.Host.UseNLog();

    // 2. Kestrel hardening & limits
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.AddServerHeader = false;
        options.Limits.MaxRequestBodySize = 10 * 1024 * 1024;
        options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(30);
        options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(2);
    });


    // 4. Databases (D1): one control DB, one database per client.
    //    There is deliberately NO NpgsqlDataSource in DI: client data is reached only through IClientDb,
    //    whose database comes from the JWT, and control data only through ControlDb.
    //    D17: these are the APP login (caratflow_app, owns nothing). The owner login (ControlOwner /
    //    ClientTemplateOwner) is for the CLI, and for Development startup migrations only.
    var connections = DatabaseConnections.FromConfiguration(builder.Configuration);
    // Factory registrations, not ready-made instances: the container disposes only what it created, so this
    // is what closes the connection pools when the host stops (each test host otherwise leaked its pools).
    builder.Services.AddSingleton(_ => new ControlDb(connections.Control));
    builder.Services.AddSingleton<IDbConnectionFactory>(_ => new DbConnectionFactory(connections.ClientTemplate));
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddHttpContextAccessor();

    // 5. Authentication: short-lived JWT carrying cid / uid / bid (see Core/Auth).
    var jwtOptions = builder.Configuration.GetSection("Jwt").Get<JwtOptions>()
        ?? throw new InvalidOperationException("Jwt section is missing.");
    // Before anything uses the key: a missing, placeholder or short key stops startup with a clear message.
    JwtKeyCheck.Ensure(jwtOptions, builder.Environment.IsDevelopment());
    builder.Services.AddSingleton(jwtOptions);
    // Refresh sessions (rotating cookie): lifetimes from the optional "Session" section.
    builder.Services.AddSingleton(builder.Configuration.GetSection(RefreshSessionOptions.Section).Get<RefreshSessionOptions>() ?? new RefreshSessionOptions());
    builder.Services.AddSingleton<JwtTokenService>();

    builder.Services
        .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            // Keep claim names exactly as issued (cid/uid/bid); no mapping to long XML-schema URIs.
            options.MapInboundClaims = false;
            options.TokenValidationParameters = jwtOptions.ValidationParameters();
            options.Events = new JwtBearerEvents
            {
                // Answer 401 in the usual ApiResponse envelope instead of an empty body.
                OnChallenge = async ctx =>
                {
                    ctx.HandleResponse();
                    var messages = ctx.HttpContext.RequestServices.GetRequiredService<MessageService>();
                    var lang = ctx.Request.Headers.AcceptLanguage.FirstOrDefault() ?? "en";
                    var msg = await messages.GetAsync(MessageCodes.Unauthorized, lang, ct: ctx.HttpContext.RequestAborted);
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await ctx.Response.WriteAsJsonAsync(ApiResponse<object>.Fail(ctx.HttpContext.TraceIdentifier, [msg]));
                },
            };
        });

    // Every endpoint requires a valid token unless it says [AllowAnonymous].
    builder.Services.AddAuthorizationBuilder()
        .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    // Roles → permissions: [RequirePermission(...)] on endpoints, checked from the client DB (30 s cache).
    // Scoped: the handler uses the request's IUserAccessService. 403s get the ApiResponse envelope.
    builder.Services.AddScoped<IAuthorizationHandler, PermissionHandler>();
    builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, ApiAuthorizationResultHandler>();

    // 5b. PAN keys (D7): from user-secrets (Development) or Pan__* env vars, never from appsettings.
    //     ValidateOnStart = check when the host starts, not at the first PAN request, so a server with a
    //     missing key fails its deploy instead of failing a customer's bill. CLI commands don't reach here.
    // D13: one client per capsule. Client:Code set = single-client mode (see ClientModeOptions).
    builder.Services.AddOptions<ClientModeOptions>().Bind(builder.Configuration.GetSection(ClientModeOptions.Section));

    builder.Services.AddOptions<PanOptions>()
        .Bind(builder.Configuration.GetSection(PanOptions.Section))
        .ValidateOnStart();
    builder.Services.AddSingleton<IValidateOptions<PanOptions>, PanOptionsValidator>();

    // Billing: the tax rule's name and the legal limits, from the optional "Billing" section.
    builder.Services.AddSingleton(builder.Configuration.GetSection(BillingSettings.Section).Get<BillingSettings>() ?? new BillingSettings());

    // The owner's evening summary (D23): the way out, checked now (the test folder refuses to start in Production), and the worker.
    var summary = builder.Configuration.GetSection(SummaryOptions.Section).Get<SummaryOptions>() ?? new SummaryOptions();
    builder.Services.AddSingleton(summary.CreateSender(builder.Environment));
    if (summary.Worker) builder.Services.AddHostedService<SummaryWorker>();

    // 6. Caching, DI Auto-Registration & Global Exception Handling
    builder.Services.AddMemoryCache();
    builder.Services.AddApplicationServices();
    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
    builder.Services.AddProblemDetails();

    // 7. CORS & Controllers (single policy registration)
    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

    builder.Services.AddCors(options =>
    {
        options.AddPolicy("UiPolicy", policy =>
        {
            if (builder.Environment.IsDevelopment())
            {
                policy.SetIsOriginAllowed(origin =>
                        Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback)
                      .AllowAnyHeader()
                      .AllowAnyMethod();
            }
            else
            {
                policy.WithOrigins(allowedOrigins)
                      .AllowAnyHeader()
                      .AllowAnyMethod();
            }
        });
    });
    builder.Services.AddControllers();
    builder.Services.AddClientLogLimit(); // per-address limit on the open client-log endpoint

    var app = builder.Build();

    // 8. Databases (D17). Production never migrates here: the `migrate` CLI (docker compose `migrate` service)
    //    runs with the owner login before the API starts, so the API process never holds the owner password.
    //    Development may migrate at startup (Database:MigrateOnStartup) for `dotnet run` convenience.
    if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
    {
        if (!app.Environment.IsDevelopment())
            throw new InvalidOperationException(
                "Database:MigrateOnStartup is for Development only. Run `CaratFlow.Api migrate clients` with the owner login instead.");
        await DevelopmentMigrateAsync(connections, app.Configuration.GetSection("DevClient").Get<DevClientOptions>());
    }

    // Always, on the APP login: not the owner nor a superuser, every grant in place, no script pending.
    // Stops startup with a message naming each missing grant and the fix; never a connection string.
    await AppRoleCheck.EnsureAsync(app.Services.GetRequiredService<ControlDb>(), app.Services.GetRequiredService<IDbConnectionFactory>(), app.Logger);

    // 9. HTTP Pipeline
    // Real client IP (login throttle) and scheme. X-Forwarded-For is believed ONLY when the request comes
    // straight from a trusted proxy (ReverseProxy:TrustedProxies, env ReverseProxy__TrustedProxies: IPs or
    // CIDRs, comma-separated; unset = loopback only), and only its last hop (ForwardLimit = 1): a client
    // cannot pick its own IP by sending the header itself. NGINX overwrites the header with $remote_addr.
    app.UseForwardedHeaders(ForwardedHeadersSetup.Build(app.Configuration["ReverseProxy:TrustedProxies"]));

    app.Use(async (context, next) =>
    {
        context.TraceIdentifier = $"CF-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        await next();
    });

    app.UseCors("UiPolicy");
    app.UseRateLimiter(); // after forwarded headers: counts per real client address
    app.UseExceptionHandler();
    app.UseAuthentication();
    app.UseMiddleware<ClientStatusMiddleware>(); // suspended client → 403 on every authenticated request
    app.UseMiddleware<UserStatusMiddleware>();   // disabled user → 401 within 30 s, whatever the token says
    app.UseAuthorization();
    app.MapControllers();

    app.Run();
}
// HostAbortedException is how test hosts / EF tooling stop the app after building it: not an error.
catch (Exception ex) when (ex is not HostAbortedException)
{
    logger.Error(ex, "CaratFlow API stopped due to an unhandled startup exception.");
    throw;
}
finally
{
    LogManager.Shutdown();
}

/// <summary>Visible to WebApplicationFactory in the test project.</summary>
public partial class Program
{
    /// <summary>
    /// DEVELOPMENT ONLY, on the OWNER login: control DB, the app login's password, the DEV client, every client DB.
    /// Every client is attempted and its schema version recorded; then startup stops if any failed.
    /// </summary>
    private static async Task DevelopmentMigrateAsync(DatabaseConnections connections, DevClientOptions? devClient)
    {
        if (!connections.HasOwner)
            throw new InvalidOperationException(
                "Database:MigrateOnStartup needs ConnectionStrings:ControlOwner and ConnectionStrings:ClientTemplateOwner.");

        DatabaseMigrator.MigrateControl(connections.ControlOwner!);
        await DatabaseLogins.EnsureAppLoginAsync(connections.ControlOwner!, connections.Control);

        await using var ownerControl = new ControlDb(connections.ControlOwner!);
        await using var ownerFactory = new DbConnectionFactory(connections.ClientTemplateOwner!);
        if (devClient is not null) await DevClientSeeder.RegisterAsync(ownerControl, ownerFactory, devClient);

        var runner = new ClientMigrationRunner(ownerControl, ownerFactory, TimeProvider.System);
        var failed = (await runner.MigrateAsync(await runner.ListClientsAsync())).Where(r => !r.Ok).ToList();
        if (failed.Count > 0)
            throw new InvalidOperationException("Client migration failed: " + string.Join("; ",
                failed.Select(r => $"{r.ClientCode} ({r.DbName}): {r.Error}")));

        if (devClient is not null) await DevClientSeeder.EnsureAdminAsync(ownerControl, ownerFactory, devClient);
    }
}
