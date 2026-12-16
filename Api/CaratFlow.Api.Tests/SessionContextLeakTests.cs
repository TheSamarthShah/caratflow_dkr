using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// set_config(..., true) must not outlive its transaction on a pooled connection (D3).
/// <para>
/// Pool size 1, so the second transaction is guaranteed the same physical connection (checked with
/// pg_backend_pid()). <c>No Reset On Close</c> is ON: by default Npgsql sends DISCARD ALL when a
/// pooled connection is reused, which would hide a session-level leak. With it off, only the
/// transaction-local flag protects us, so the test fails if someone switches to a session-level SET.
/// </para>
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SessionContextLeakTests(PostgresFixture db)
{
    private const string ReadUserSql = "SELECT current_setting('app.current_user_id', true)";
    private const string ReadBranchSql = "SELECT current_setting('app.current_branch_id', true)";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Acting_user_does_not_leak_to_the_next_transaction(bool commit)
    {
        var client = db.ClientA;
        await using var factory = NoResetFactory();
        var clientDb = new ClientDb(new FakeClientContext(client, client.UserId, client.HomeBranchId), factory);

        int firstPid;
        await using (var scope = await clientDb.BeginWriteAsync())
        {
            firstPid = await scope.Connection.ExecuteScalarAsync<int>("SELECT pg_backend_pid()", transaction: scope.Transaction);
            Assert.Equal(client.UserId, await scope.Connection.ExecuteScalarAsync<string>(ReadUserSql, transaction: scope.Transaction));
            Assert.Equal(client.HomeBranchId.ToString(), await scope.Connection.ExecuteScalarAsync<string>(ReadBranchSql, transaction: scope.Transaction));
            if (commit) await scope.CommitAsync();
        }

        await using var conn = await clientDb.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var secondPid = await conn.ExecuteScalarAsync<int>("SELECT pg_backend_pid()", transaction: tx);

        Assert.Equal(firstPid, secondPid); // same physical connection, or the test proves nothing
        // After a local set_config ends, PostgreSQL reports '' (the placeholder exists) rather than NULL.
        Assert.True(string.IsNullOrEmpty(await conn.ExecuteScalarAsync<string>(ReadUserSql, transaction: tx)));
        Assert.True(string.IsNullOrEmpty(await conn.ExecuteScalarAsync<string>(ReadBranchSql, transaction: tx)));
    }

    /// <summary>Control: proves this setup WOULD catch a leak, so the test above is meaningful.</summary>
    [Fact]
    public async Task Setup_detects_a_session_level_leak()
    {
        await using var factory = NoResetFactory();
        var source = factory.DataSourceFor(db.ClientA.DbName);

        await using (var conn = await source.OpenConnectionAsync())
        {
            await conn.ExecuteAsync("SELECT set_config('app.current_user_id', 'leaked', false)"); // session-level: wrong
        }

        await using (var conn = await source.OpenConnectionAsync())
        {
            Assert.Equal("leaked", await conn.ExecuteScalarAsync<string>(ReadUserSql));
        }
    }

    private DbConnectionFactory NoResetFactory() =>
        new(new NpgsqlConnectionStringBuilder(db.ClientTemplate) { NoResetOnClose = true, MaxPoolSize = 1 }.ConnectionString);
}
