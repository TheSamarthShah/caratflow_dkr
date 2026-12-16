using Npgsql;

namespace CaratFlow.Api.Common.Clients;

/// <summary>
/// Connection source for the control database (<c>caratflow_control</c>): clients, logins, messages.
/// A separate type (not a bare <see cref="NpgsqlDataSource"/>) so nothing can inject "some database"
/// by accident: client data goes through <see cref="IClientDb"/>, control data through this.
/// Registered as a singleton in Program.cs; the DI container disposes it (and its pool) on shutdown.
/// </summary>
public sealed class ControlDb(string connectionString) : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource = NpgsqlDataSource.Create(connectionString);

    public string ConnectionString { get; } = connectionString;

    public ValueTask<NpgsqlConnection> OpenAsync(CancellationToken ct = default) =>
        _dataSource.OpenConnectionAsync(ct);

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();
}
