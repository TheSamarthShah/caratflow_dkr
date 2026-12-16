using System.Collections.Concurrent;
using Npgsql;

namespace CaratFlow.Api.Common.Clients;

public interface IDbConnectionFactory
{
    /// <summary>Connection string for one client database (template + <paramref name="dbName"/>).</summary>
    string ConnectionStringFor(string dbName);

    /// <summary>
    /// The pooled data source for one client database. Created once per database and reused:
    /// a connection pool belongs to a data source, so a new one per request would mean no pooling.
    /// </summary>
    NpgsqlDataSource DataSourceFor(string dbName);
}

/// <summary>
/// Builds client connection strings from ONE configured template (host, port, credentials and any
/// pool settings; no database) plus the client's <c>db_name</c> from the control database.
/// <para>
/// Uses <see cref="NpgsqlConnectionStringBuilder"/>, never string concatenation: a db_name containing
/// <c>;</c> or <c>=</c> can then only ever be a (non-existent) database name, not extra connection options.
/// </para>
/// No pool cap is imposed here (one release per client): pool settings, if any, come from the template.
/// Registered as a singleton in Program.cs (not via [Singleton]) because it takes a plain value.
/// </summary>
public sealed class DbConnectionFactory : IDbConnectionFactory, IAsyncDisposable
{
    private readonly string _template;
    private readonly ConcurrentDictionary<string, Lazy<NpgsqlDataSource>> _sources = new(StringComparer.Ordinal);

    public DbConnectionFactory(string template)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        _template = template;
    }

    public string ConnectionStringFor(string dbName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbName);
        return new NpgsqlConnectionStringBuilder(_template) { Database = dbName }.ConnectionString;
    }

    public NpgsqlDataSource DataSourceFor(string dbName) =>
        // Lazy<T> so two concurrent first requests for the same client create ONE data source;
        // GetOrAdd alone may run the factory twice and leak the loser's pool.
        _sources.GetOrAdd(dbName, name => new Lazy<NpgsqlDataSource>(
            () => NpgsqlDataSource.Create(ConnectionStringFor(name)))).Value;

    public async ValueTask DisposeAsync()
    {
        foreach (var source in _sources.Values)
        {
            if (source.IsValueCreated) await source.Value.DisposeAsync();
        }
        _sources.Clear();
    }
}
