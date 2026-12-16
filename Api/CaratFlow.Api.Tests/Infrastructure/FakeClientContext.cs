using CaratFlow.Api.Common.Clients;

namespace CaratFlow.Api.Tests.Infrastructure;

/// <summary>Stands in for the JWT-backed context when a test drives ClientDb / repositories directly.</summary>
public sealed class FakeClientContext(TestClient client, string userId, long branchId) : IClientContext
{
    public long ClientId => client.Id;
    public string UserId => userId;
    public long BranchId => branchId;

    public ValueTask<ClientRecord> GetClientAsync(CancellationToken ct = default) =>
        ValueTask.FromResult(new ClientRecord(client.Id, client.Code, client.DbName, ClientStatus.Active));
}
