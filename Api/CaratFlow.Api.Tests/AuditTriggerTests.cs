using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Saves through BaseRepository against a real audited table (core.parties):
/// the trigger fills created_by / updated_by from set_config and maintains row_version (D4).
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AuditTriggerTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly DbConnectionFactory _factory = new(db.ClientTemplate);

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Save_fills_created_by_and_updated_by_from_the_acting_user()
    {
        var client = db.ClientA;
        var (id, version) = await InsertAsync(AsUser(client.UserId), "First name");

        var afterInsert = await ReadAuditAsync(client, id);
        Assert.Equal(client.UserId, afterInsert.CreatedBy);
        Assert.Equal(client.UserId, afterInsert.UpdatedBy);

        // Update as the manager: updated_by moves, created_by stays.
        await AsUser(client.SecondUserId).SaveAsync(Update(id, "Second name", version));

        var afterUpdate = await ReadAuditAsync(client, id);
        Assert.Equal(client.UserId, afterUpdate.CreatedBy);
        Assert.Equal(client.SecondUserId, afterUpdate.UpdatedBy);
    }

    [Fact]
    public async Task Row_version_starts_at_1_and_increments_on_every_update()
    {
        var repo = AsUser(db.ClientA.UserId);
        var (id, v1) = await InsertAsync(repo, "v1");
        Assert.Equal(1, v1);

        var v2 = (await repo.SaveAsync(Update(id, "v2", v1))).RowVersions![id];
        var v3 = (await repo.SaveAsync(Update(id, "v3", v2))).RowVersions![id];

        Assert.Equal(2, v2);
        Assert.Equal(3, v3);
        Assert.Equal(3, (await ReadAuditAsync(db.ClientA, id)).RowVersion);
    }

    [Fact]
    public async Task Update_with_a_stale_row_version_is_a_409_conflict_and_changes_nothing()
    {
        var repo = AsUser(db.ClientA.UserId);
        var (id, v1) = await InsertAsync(repo, "original");
        await repo.SaveAsync(Update(id, "first save wins", v1)); // someone else saved: now v2

        var ex = await Assert.ThrowsAsync<AppException>(() => repo.SaveAsync(Update(id, "lost update", v1)));

        Assert.Equal(409, ex.StatusCode);
        Assert.Equal(MessageCodes.ConcurrencyConflict, ex.Errors.Single().MessageCode);
        Assert.Equal(2, (await ReadAuditAsync(db.ClientA, id)).RowVersion);
    }

    [Fact]
    public async Task Two_concurrent_updates_of_the_same_version_one_wins_one_gets_409()
    {
        var (id, v1) = await InsertAsync(AsUser(db.ClientA.UserId), "original");

        // Two users, two connections, both holding v1. The first transaction holds the row lock until it
        // commits; the second waits on it, re-checks "row_version = v1" against the committed row (READ
        // COMMITTED re-evaluates the WHERE after the wait), finds 0 rows and reports the conflict.
        // A barrier releases both at once so they really overlap.
        using var start = new Barrier(2);
        Task<SaveResult<long>> Save(string userId, string name) => Task.Run(async () =>
        {
            start.SignalAndWait();
            return await AsUser(userId).SaveAsync(Update(id, name, v1));
        });

        var results = await Task.WhenAll(
            Save(db.ClientA.UserId, "cashier wins?").ContinueWith(t => (Exception?)t.Exception?.InnerException),
            Save(db.ClientA.SecondUserId, "manager wins?").ContinueWith(t => (Exception?)t.Exception?.InnerException));

        var failures = results.Where(e => e is not null).ToList();
        var conflict = Assert.IsType<AppException>(Assert.Single(failures));
        Assert.Equal(409, conflict.StatusCode);
        Assert.Equal(MessageCodes.ConcurrencyConflict, conflict.Errors.Single().MessageCode);
        Assert.Equal(v1 + 1, (await ReadAuditAsync(db.ClientA, id)).RowVersion); // exactly one update landed
    }

    [Fact]
    public async Task Delete_with_a_stale_row_version_is_a_409_conflict_and_keeps_the_row()
    {
        var repo = AsUser(db.ClientA.UserId);
        var (id, v1) = await InsertAsync(repo, "keep me");
        await repo.SaveAsync(Update(id, "edited", v1));

        var ex = await Assert.ThrowsAsync<AppException>(() => repo.SaveAsync(new SaveObj<TestParty>
        {
            Delete = [new TestParty { Id = id, RowVersion = v1 }],
        }));

        Assert.Equal(409, ex.StatusCode);
        Assert.Equal(2, (await ReadAuditAsync(db.ClientA, id)).RowVersion);
    }

    [Fact]
    public async Task Row_version_sent_by_the_client_cannot_overwrite_the_trigger()
    {
        // Even a statement that sets row_version directly is overridden: the trigger owns it.
        var (id, v1) = await InsertAsync(AsUser(db.ClientA.UserId), "x");
        await using var conn = db.OpenClient(db.ClientA);
        await conn.ExecuteAsync("UPDATE core.parties SET row_version = 999 WHERE id = @Id", new { Id = id });

        Assert.Equal(v1 + 1, (await ReadAuditAsync(db.ClientA, id)).RowVersion);
    }

    [Fact]
    public async Task Update_without_row_version_fails_loudly()
    {
        var repo = AsUser(db.ClientA.UserId);
        var (id, _) = await InsertAsync(repo, "x");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.SaveAsync(new SaveObj<TestParty> { Update = [new TestParty { Id = id, Name = "y" }] }));
    }

    private TestPartyRepository AsUser(string userId) =>
        new(new ClientDb(new FakeClientContext(db.ClientA, userId, db.ClientA.HomeBranchId), _factory));

    private static async Task<(long Id, int Version)> InsertAsync(TestPartyRepository repo, string name)
    {
        var result = await repo.SaveAsync(new SaveObj<TestParty>
        {
            Add = [new TestParty { PartyCode = $"P-{Guid.NewGuid():N}"[..20], Name = name }],
        });
        var id = result.InsertedKeys.Single();
        return (id, result.RowVersions![id]);
    }

    private static SaveObj<TestParty> Update(long id, string name, int rowVersion) =>
        new() { Update = [new TestParty { Id = id, Name = name, RowVersion = rowVersion }] };

    private async Task<AuditRow> ReadAuditAsync(TestClient client, long id)
    {
        await using var conn = db.OpenClient(client);
        return await conn.QuerySingleAsync<AuditRow>(
            "SELECT created_by, updated_by, row_version FROM core.parties WHERE id = @Id", new { Id = id });
    }

    private sealed record AuditRow(string? CreatedBy, string? UpdatedBy, int RowVersion);
}

public sealed class TestParty : IHasRowVersion
{
    public long Id { get; init; }
    public string PartyCode { get; init; } = "";
    public string Name { get; init; } = "";
    public int? RowVersion { get; init; }
}

/// <summary>Smallest real repository over core.parties (which has the full audit trigger).</summary>
public sealed class TestPartyRepository(IClientDb db) : BaseRepository<TestParty, long>(db)
{
    protected override string TableName => "core.parties";
    protected override string KeyColumn => "id";
    protected override IReadOnlyList<string> InsertColumns => ["party_code", "name"];
    protected override IReadOnlyList<string> UpdateColumns => ["name"];
    protected override long GetKey(TestParty entity) => entity.Id;
    protected override object MapToParameters(TestParty e) => new { id = e.Id, party_code = e.PartyCode, name = e.Name };
}
