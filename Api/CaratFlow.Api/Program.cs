using System.Reflection;
using Dapper;
using DbUp;
using DbUp.Engine;
using DbUp.Support;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

// Map PostgreSQL snake_case columns to C# PascalCase properties
DefaultTypeMap.MatchNamesWithUnderscores = true;

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("DefaultConnection is missing.");

// Register pooled PostgreSQL connection factory
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
builder.Services.AddControllers();

var app = builder.Build();

// 1. Create the database if it does not exist
EnsureDatabase.For.PostgresqlDatabase(connectionString);

// 2. Run versioned schema scripts once, then idempotent seed scripts every startup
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

app.MapControllers();
app.Run();