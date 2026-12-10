using System.Reflection;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Middleware;
using Dapper;
using DbUp;
using DbUp.Engine;
using DbUp.Support;
using NLog;
using NLog.Web;
using Npgsql;

var logger = LogManager.Setup().LoadConfigurationFromAppSettings().GetCurrentClassLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // 1. NLog
    builder.Logging.ClearProviders();
    builder.Host.UseNLog();

    // 2. Dapper snake_case -> PascalCase mapping
    DefaultTypeMap.MatchNamesWithUnderscores = true;

    // 3. PostgreSQL DataSource
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("DefaultConnection is missing.");

    builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));

    // 4. Caching, DI Auto-Registration & Global Exception Handling
    builder.Services.AddMemoryCache();
    builder.Services.AddApplicationServices();
    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
    builder.Services.AddProblemDetails();

    // 5. CORS & Controllers
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("UiPolicy", policy =>
            policy.WithOrigins("http://localhost:4200")
                  .AllowAnyHeader()
                  .AllowAnyMethod());
    });
    builder.Services.AddControllers();

    var app = builder.Build();

    // 6. Create DB & Run DbUp Migrations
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

    // 7. HTTP Pipeline (TraceId must be set before UseExceptionHandler)
    app.Use(async (context, next) =>
    {
        context.TraceIdentifier = $"CF-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        await next();
    });
    app.UseExceptionHandler();
    app.UseCors("UiPolicy");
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