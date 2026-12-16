using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Middleware;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Core.Auth.Access;
using CaratFlow.Api.Core.Clients;
using CaratFlow.Api.Core.Clients.Cli;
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

    // 3. Dapper snake_case -> PascalCase mapping
    DefaultTypeMap.MatchNamesWithUnderscores = true;
    DapperTypeHandlers.Register();

    // 4. Databases (D1): one control DB, one database per client.
    //    There is deliberately NO NpgsqlDataSource in DI: client data is reached only through IClientDb,
    //    whose database comes from the JWT, and control data only through ControlDb.
    var controlConnectionString = builder.Configuration.GetConnectionString("Control")
        ?? throw new InvalidOperationException("ConnectionStrings:Control is missing.");
    var clientTemplate = builder.Configuration.GetConnectionString("ClientTemplate")
        ?? throw new InvalidOperationException("ConnectionStrings:ClientTemplate is missing.");
    builder.Services.AddSingleton(new ControlDb(controlConnectionString));
    builder.Services.AddSingleton<IDbConnectionFactory>(new DbConnectionFactory(clientTemplate));
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddHttpContextAccessor();

    // 5. Authentication: short-lived JWT carrying cid / uid / bid (see Core/Auth).
    var jwtOptions = builder.Configuration.GetSection("Jwt").Get<JwtOptions>()
        ?? throw new InvalidOperationException("Jwt section is missing.");
    jwtOptions.EnsureValid(); // stops startup with a clear message when JWT_SIGNING_KEY is missing or weak
    builder.Services.AddSingleton(jwtOptions);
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
    // D14: [RequirePermission(...)] → PermissionHandler (role read from the DB, cached 30 s); a refusal is
    // answered 403 PERMISSION_DENIED in the ApiResponse envelope.
    builder.Services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
    builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, PermissionResultHandler>();

    // 5b. PAN keys (D7): from user-secrets (Development) or Pan__* env vars, never from appsettings.
    //     ValidateOnStart = check when the host starts, not at the first PAN request, so a server with a
    //     missing key fails its deploy instead of failing a customer's bill. CLI commands don't reach here.
    // D13: one client per capsule. Client:Code set = single-client mode (see ClientModeOptions).
    builder.Services.AddOptions<ClientModeOptions>().Bind(builder.Configuration.GetSection(ClientModeOptions.Section));

    builder.Services.AddOptions<PanOptions>()
        .Bind(builder.Configuration.GetSection(PanOptions.Section))
        .ValidateOnStart();
    builder.Services.AddSingleton<IValidateOptions<PanOptions>, PanOptionsValidator>();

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

    var app = builder.Build();

    // 8. Migrations: control DB first, then every client DB.
    //    TODO (part 2): with many clients, migrate in parallel / from a provisioning job, not at startup.
    var controlDb = app.Services.GetRequiredService<ControlDb>();
    var connectionFactory = app.Services.GetRequiredService<IDbConnectionFactory>();

    DatabaseMigrator.MigrateControl(controlConnectionString);

    var devClient = app.Environment.IsDevelopment()
        ? app.Configuration.GetSection("DevClient").Get<DevClientOptions>()
        : null;
    if (devClient is not null)
    {
        await DevClientSeeder.RegisterAsync(controlDb, connectionFactory, devClient);
    }

    // Every client is attempted and its schema version recorded; then startup stops if any failed,
    // so the API never serves a client whose schema is behind. `migrate clients` does the same from the CLI.
    var migrationRunner = new ClientMigrationRunner(controlDb, connectionFactory, TimeProvider.System);
    var failedClients = (await migrationRunner.MigrateAsync(await migrationRunner.ListClientsAsync()))
        .Where(r => !r.Ok)
        .ToList();
    if (failedClients.Count > 0)
    {
        throw new InvalidOperationException("Client migration failed: " + string.Join("; ",
            failedClients.Select(r => $"{r.ClientCode} ({r.DbName}): {r.Error}")));
    }

    if (devClient is not null)
    {
        await DevClientSeeder.EnsureAdminAsync(controlDb, connectionFactory, devClient);
    }

    // 9. HTTP Pipeline
    app.UseForwardedHeaders(new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
    });

    app.Use(async (context, next) =>
    {
        context.TraceIdentifier = $"CF-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        await next();
    });

    app.UseCors("UiPolicy");
    app.UseExceptionHandler();
    app.UseAuthentication();
    app.UseMiddleware<ClientStatusMiddleware>(); // suspended client → 403 on every authenticated request
    app.UseMiddleware<UserAccessMiddleware>();   // disabled user/login → 401; loads role for [RequirePermission]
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
public partial class Program;
