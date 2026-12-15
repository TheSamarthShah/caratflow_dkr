using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Middleware;
using Dapper;
using DbUp;
using DbUp.Engine;
using DbUp.Support;
using Microsoft.AspNetCore.HttpOverrides;
using NLog;
using NLog.Web;
using Npgsql;
using System.Reflection;

var logger = LogManager.Setup().LoadConfigurationFromAppSettings().GetCurrentClassLogger();

try
{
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

    // 4. PostgreSQL DataSource
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("DefaultConnection is missing.");

    builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));

    // 5. Caching, DI Auto-Registration & Global Exception Handling
    builder.Services.AddMemoryCache();
    builder.Services.AddApplicationServices();
    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
    builder.Services.AddProblemDetails();

    // 6. CORS & Controllers (single policy registration)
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

    // 7. Create DB & Run DbUp Migrations
    EnsureDatabase.For.PostgresqlDatabase(connectionString);

    var upgrader = DeployChanges.To
        .PostgresqlDatabase(connectionString)
        .WithScriptsEmbeddedInAssembly(
            Assembly.GetExecutingAssembly(),
            s => s.Contains(".Database.Scripts."),
            new SqlScriptOptions { ScriptType = ScriptType.RunOnce })
        .WithScriptsEmbeddedInAssembly(
            Assembly.GetExecutingAssembly(),
            s => s.Contains(".Database.Seed."),
            new SqlScriptOptions { ScriptType = ScriptType.RunAlways })
        .WithTransactionPerScript()
        .LogToConsole()
        .Build();

    var result = upgrader.PerformUpgrade();
    if (!result.Successful)
    {
        throw new Exception("Database migration failed.", result.Error);
    }

    // 8. HTTP Pipeline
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
    app.MapControllers();

    app.Run();
}
catch (Exception ex)
{
    logger.Error(ex, "CaratFlow API stopped due to an unhandled startup exception.");
    throw;
}
finally
{
    LogManager.Shutdown();
}