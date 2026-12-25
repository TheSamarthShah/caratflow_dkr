using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Documents;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// D6: posted documents are append-only, enforced twice: BaseRepository (clean 409) and the database
/// guard (script 103), so raw SQL can't bypass it. No real document table exists yet, so each test uses
/// a scratch header + line table in client A's database, guarded exactly as billing tables will be.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PostedDocumentTests(PostgresFixture db) : IAsyncLifetime
{
    /// <summary>The login <see cref="PostgresFixture"/> provisions as owner: also its core.users id.</summary>
    private const string OwnerId = "owner";

    private readonly DbConnectionFactory _factory = new(db.ClientTemplate);
    private TestClient Client => db.ClientA;

    public async Task InitializeAsync()
    {
        await using var conn = db.OpenClient(Client);
        await conn.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS sales.tst_doc (
                id          BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                doc_no      VARCHAR(40)    NOT NULL,
                branch_id   BIGINT         NOT NULL DEFAULT NULLIF(current_setting('app.current_branch_id', true), '')::bigint,
                total_inr   NUMERIC(14, 2) NOT NULL DEFAULT 0,
                status      VARCHAR(10)    NOT NULL DEFAULT 'DRAFT',
                void_reason TEXT,
                voided_at   TIMESTAMPTZ,
                voided_by   VARCHAR(60),
                created_at  TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
                created_by  VARCHAR(60),
                updated_at  TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
                updated_by  VARCHAR(60),
                row_version INTEGER        NOT NULL DEFAULT 1
            );
            CREATE TABLE IF NOT EXISTS sales.tst_doc_line (
                id          BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                doc_id      BIGINT         NOT NULL REFERENCES sales.tst_doc(id) ON DELETE CASCADE,
                amount_inr  NUMERIC(14, 2) NOT NULL DEFAULT 0,
                created_at  TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
                created_by  VARCHAR(60),
                updated_at  TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
                updated_by  VARCHAR(60),
                row_version INTEGER        NOT NULL DEFAULT 1
            );
            CALL core.sync_audit_triggers();
            CALL core.attach_posted_guard('sales.tst_doc');
            CALL core.attach_posted_guard('sales.tst_doc_line', 'sales.tst_doc', 'doc_id');
            """);
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    // ---------------------------------------------------------------- repository

    [Fact]
    public async Task Draft_can_be_edited_and_posted_then_repository_refuses_update()
    {
        var repo = Repo(Client.UserId);
        var (id, v1) = await InsertAsync(repo, DocumentStatus.Draft);

        var v2 = (await repo.SaveAsync(Update(id, "edited", DocumentStatus.Draft, v1))).RowVersions![id];
        var v3 = (await repo.SaveAsync(Update(id, "edited", DocumentStatus.Posted, v2))).RowVersions![id];

        var ex = await Assert.ThrowsAsync<AppException>(() => repo.SaveAsync(Update(id, "sneaky edit", DocumentStatus.Posted, v3)));

        Assert.Equal(409, ex.StatusCode);
        Assert.Equal(MessageCodes.DocumentPosted, ex.Errors.Single().MessageCode);
        Assert.Equal("edited", (await ReadAsync(id))!.DocNo);
    }

    [Fact]
    public async Task Repository_refuses_delete_of_posted_document()
    {
        var repo = Repo(Client.UserId);
        var (id, v1) = await InsertAsync(repo, DocumentStatus.Posted);

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            repo.SaveAsync(new SaveObj<TestDoc> { Delete = [new TestDoc { Id = id, RowVersion = v1 }] }));

        Assert.Equal(MessageCodes.DocumentPosted, ex.Errors.Single().MessageCode);
        Assert.NotNull(await ReadAsync(id));
    }

    [Fact]
    public async Task Repository_checks_stored_status_not_the_status_the_client_sends()
    {
        // A client claiming "DRAFT" for a posted row must not get through.
        var repo = Repo(Client.UserId);
        var (id, v1) = await InsertAsync(repo, DocumentStatus.Posted);

        var ex = await Assert.ThrowsAsync<AppException>(() => repo.SaveAsync(Update(id, "x", DocumentStatus.Draft, v1)));

        Assert.Equal(MessageCodes.DocumentPosted, ex.Errors.Single().MessageCode);
        Assert.Equal(DocumentStatus.Posted, (await ReadAsync(id))!.Status);
    }

    [Fact]
    public async Task Draft_can_be_deleted()
    {
        var repo = Repo(Client.UserId);
        var (id, v1) = await InsertAsync(repo, DocumentStatus.Draft);

        await repo.SaveAsync(new SaveObj<TestDoc> { Delete = [new TestDoc { Id = id, RowVersion = v1 }] });

        Assert.Null(await ReadAsync(id));
    }

    // ---------------------------------------------------------------- database guard (raw SQL)

    [Fact]
    public async Task Trigger_refuses_raw_update_delete_and_truncate_of_posted_document()
    {
        var (id, _) = await InsertAsync(Repo(Client.UserId), DocumentStatus.Posted);

        await AssertSqlStateAsync(PostgresErrorMap.DocumentPosted,
            "UPDATE sales.tst_doc SET total_inr = 1 WHERE id = @Id", id);
        await AssertSqlStateAsync(PostgresErrorMap.DocumentPosted,
            "UPDATE sales.tst_doc SET status = 'DRAFT' WHERE id = @Id", id);
        await AssertSqlStateAsync(PostgresErrorMap.DocumentPosted,
            "DELETE FROM sales.tst_doc WHERE id = @Id", id);
        await AssertSqlStateAsync(PostgresErrorMap.DocumentPosted,
            "TRUNCATE sales.tst_doc_line", id);

        Assert.Equal(DocumentStatus.Posted, (await ReadAsync(id))!.Status);
    }

    [Fact]
    public async Task Trigger_refuses_line_changes_on_a_posted_document_but_allows_them_on_a_draft()
    {
        var repo = Repo(Client.UserId);
        var (draftId, draftVersion) = await InsertAsync(repo, DocumentStatus.Draft);
        await ExecAsAsync(Client.UserId, "INSERT INTO sales.tst_doc_line (doc_id, amount_inr) VALUES (@Id, 100)", draftId);

        // Post the document: from now on its lines are frozen too.
        await repo.SaveAsync(Update(draftId, "D", DocumentStatus.Posted, draftVersion));

        await AssertSqlStateAsync(PostgresErrorMap.DocumentPosted,
            "INSERT INTO sales.tst_doc_line (doc_id, amount_inr) VALUES (@Id, 5)", draftId);
        await AssertSqlStateAsync(PostgresErrorMap.DocumentPosted,
            "UPDATE sales.tst_doc_line SET amount_inr = 1 WHERE doc_id = @Id", draftId);
        await AssertSqlStateAsync(PostgresErrorMap.DocumentPosted,
            "DELETE FROM sales.tst_doc_line WHERE doc_id = @Id", draftId);

        await using var conn = db.OpenClient(Client);
        Assert.Equal(100m, await conn.ExecuteScalarAsync<decimal>(
            "SELECT SUM(amount_inr) FROM sales.tst_doc_line WHERE doc_id = @Id", new { Id = draftId }));
    }

    [Fact]
    public async Task Raw_void_needs_a_reason_the_owner_and_no_other_change()
    {
        var (id, _) = await InsertAsync(Repo(Client.UserId), DocumentStatus.Posted);

        await AssertSqlStateAsync(PostgresErrorMap.VoidReasonRequired,
            "UPDATE sales.tst_doc SET status = 'VOID', void_reason = '  ' WHERE id = @Id", id, OwnerId);
        await AssertSqlStateAsync(PostgresErrorMap.VoidOwnerOnly,
            "UPDATE sales.tst_doc SET status = 'VOID', void_reason = 'typo' WHERE id = @Id", id, Client.UserId);
        await AssertSqlStateAsync(PostgresErrorMap.VoidOwnerOnly,
            "UPDATE sales.tst_doc SET status = 'VOID', void_reason = 'typo' WHERE id = @Id", id, actingUser: null);
        await AssertSqlStateAsync(PostgresErrorMap.DocumentPosted,
            "UPDATE sales.tst_doc SET status = 'VOID', void_reason = 'typo', total_inr = 1 WHERE id = @Id", id, OwnerId);

        // voided_by comes from the session, whatever the statement says.
        await ExecAsAsync(OwnerId,
            "UPDATE sales.tst_doc SET status = 'VOID', void_reason = 'typo', voided_by = 'someone-else' WHERE id = @Id", id);
        var row = (await ReadAsync(id))!;
        Assert.Equal(DocumentStatus.Void, row.Status);
        Assert.Equal(OwnerId, row.VoidedBy);
        Assert.NotNull(row.VoidedAt);

        // A void row is final.
        await AssertSqlStateAsync(PostgresErrorMap.DocumentPosted,
            "UPDATE sales.tst_doc SET void_reason = 'changed my mind' WHERE id = @Id", id, OwnerId);
    }

    // ---------------------------------------------------------------- void through the repository

    [Fact]
    public async Task Provisioned_owner_has_the_owner_role()
    {
        await using var conn = db.OpenClient(Client);
        Assert.Equal(Roles.Owner, await conn.ExecuteScalarAsync<string>(
            "SELECT role FROM core.users WHERE id = @Id", new { Id = OwnerId }));
    }

    [Fact]
    public async Task Owner_voids_a_posted_document_with_a_reason()
    {
        var (id, v1) = await InsertAsync(Repo(Client.UserId), DocumentStatus.Posted);

        var v2 = await Repo(OwnerId).VoidAsync(id, v1, "  Wrong customer  ");

        var row = (await ReadAsync(id))!;
        Assert.Equal(v1 + 1, v2);
        Assert.Equal(DocumentStatus.Void, row.Status);
        Assert.Equal("Wrong customer", row.VoidReason);
        Assert.Equal(OwnerId, row.VoidedBy);

        var again = await Assert.ThrowsAsync<AppException>(() => Repo(OwnerId).VoidAsync(id, v2, "again"));
        Assert.Equal(MessageCodes.DocumentPosted, again.Errors.Single().MessageCode);
    }

    [Fact]
    public async Task Void_is_refused_for_non_owner_blank_reason_stale_version_and_drafts()
    {
        var (posted, v1) = await InsertAsync(Repo(Client.UserId), DocumentStatus.Posted);
        var (draft, d1) = await InsertAsync(Repo(Client.UserId), DocumentStatus.Draft);

        var notOwner = await Assert.ThrowsAsync<AppException>(() => Repo(Client.SecondUserId).VoidAsync(posted, v1, "reason"));
        Assert.Equal((403, MessageCodes.VoidOwnerOnly), (notOwner.StatusCode, notOwner.Errors.Single().MessageCode));

        var blank = await Assert.ThrowsAsync<AppException>(() => Repo(OwnerId).VoidAsync(posted, v1, " "));
        Assert.Equal((422, MessageCodes.VoidReasonRequired), (blank.StatusCode, blank.Errors.Single().MessageCode));

        var stale = await Assert.ThrowsAsync<AppException>(() => Repo(OwnerId).VoidAsync(posted, v1 + 5, "reason"));
        Assert.Equal((409, MessageCodes.ConcurrencyConflict), (stale.StatusCode, stale.Errors.Single().MessageCode));

        var notPosted = await Assert.ThrowsAsync<AppException>(() => Repo(OwnerId).VoidAsync(draft, d1, "reason"));
        Assert.Equal(MessageCodes.DocumentNotPosted, notPosted.Errors.Single().MessageCode);

        Assert.Equal(DocumentStatus.Posted, (await ReadAsync(posted))!.Status);
    }

    [Fact]
    public async Task A_document_of_another_branch_is_not_voided_and_not_named()
    {
        var (id, v1) = await InsertAsync(Repo(Client.UserId), DocumentStatus.Posted); // home branch

        var elsewhere = new TestDocRepository(new ClientDb(new FakeClientContext(Client, OwnerId, Client.OtherBranchId), _factory));
        var refused = await Assert.ThrowsAsync<AppException>(() => elsewhere.VoidAsync(id, v1, "reason"));

        Assert.Equal((404, MessageCodes.NotFound), (refused.StatusCode, refused.Errors.Single().MessageCode));
        Assert.Equal(DocumentStatus.Posted, (await ReadAsync(id))!.Status);
    }

    // ---------------------------------------------------------------- endpoint

    [Fact]
    public async Task Void_endpoint_validates_the_body_and_knows_no_document_types_yet()
    {
        var http = db.App.CreateClient();
        var login = await http.LoginAsAsync(Client, RoleLogins.Owner); // only the owner reaches the void endpoint
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);

        var blank = await http.PostAsJsonAsync("/api/documents/sale.invoice/1/void", new VoidDocumentRequest(" ", 1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blank.StatusCode);
        Assert.Equal(MessageCodes.VoidReasonRequired, (await blank.ReadAsync<object>()).Messages.Single().Code);

        var unknown = await http.PostAsJsonAsync("/api/documents/sale.invoice/1/void", new VoidDocumentRequest("reason", 1));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private TestDocRepository Repo(string userId) =>
        new(new ClientDb(new FakeClientContext(Client, userId, Client.HomeBranchId), _factory));

    private static async Task<(long Id, int Version)> InsertAsync(TestDocRepository repo, string status)
    {
        var result = await repo.SaveAsync(new SaveObj<TestDoc>
        {
            Add = [new TestDoc { DocNo = $"D-{Guid.NewGuid():N}"[..20], Status = status }],
        });
        var id = result.InsertedKeys.Single();
        return (id, result.RowVersions![id]);
    }

    private static SaveObj<TestDoc> Update(long id, string docNo, string status, int rowVersion) =>
        new() { Update = [new TestDoc { Id = id, DocNo = docNo, Status = status, RowVersion = rowVersion }] };

    private async Task<DocRow?> ReadAsync(long id)
    {
        await using var conn = db.OpenClient(Client);
        return await conn.QuerySingleOrDefaultAsync<DocRow>(
            "SELECT doc_no, status, void_reason, voided_by, voided_at FROM sales.tst_doc WHERE id = @Id", new { Id = id });
    }

    /// <summary>Raw SQL in a transaction whose acting user is set like the API sets it (D3).</summary>
    private async Task ExecAsAsync(string? actingUser, string sql, long id)
    {
        await using var conn = db.OpenClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        if (actingUser is not null)
        {
            await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = actingUser }, tx);
        }
        await conn.ExecuteAsync(sql, new { Id = id }, tx);
        await tx.CommitAsync();
    }

    private Task AssertSqlStateAsync(string sqlState, string sql, long id) =>
        AssertSqlStateAsync(sqlState, sql, id, Client.UserId);

    private async Task AssertSqlStateAsync(string sqlState, string sql, long id, string? actingUser)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsAsync(actingUser, sql, id));
        Assert.Equal(sqlState, ex.SqlState);
    }

    private sealed record DocRow(string DocNo, string Status, string? VoidReason, string? VoidedBy, DateTime? VoidedAt);
}

public sealed class TestDoc : IPostedDocument
{
    public long Id { get; init; }
    public string DocNo { get; init; } = "";
    public string Status { get; init; } = DocumentStatus.Draft;
    public int? RowVersion { get; init; }
}

/// <summary>What a billing repository will look like: a DocumentRepository over a guarded table.</summary>
public sealed class TestDocRepository(IClientDb db) : DocumentRepository<TestDoc>(db)
{
    public override string DocType => "test.doc";
    protected override string TableName => "sales.tst_doc";
    protected override string KeyColumn => "id";
    protected override IReadOnlyList<string> InsertColumns => ["doc_no", "status"];
    protected override IReadOnlyList<string> UpdateColumns => ["doc_no", "status"];
    protected override long GetKey(TestDoc entity) => entity.Id;
    protected override object MapToParameters(TestDoc e) => new { id = e.Id, doc_no = e.DocNo, status = e.Status };
}
