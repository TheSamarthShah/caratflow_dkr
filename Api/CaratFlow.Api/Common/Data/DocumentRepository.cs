using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Common.Data;

/// <summary>A document type that can be voided through <c>POST api/documents/{docType}/{id}/void</c>.</summary>
public interface IVoidableDocument
{
    /// <summary>
    /// Server-registered name, such as <c>purchase.receipt</c>. The client names a document type, never a table:
    /// like lookup ids, the mapping to SQL stays on the server. Not <see cref="DocumentTypes.SalesInvoice"/>: a bill
    /// is voided by its own endpoint (<c>POST api/sales/invoices/{id}/void</c>, refunds and stock; migration 116).
    /// </summary>
    string DocType { get; }

    /// <summary>Voids a POSTED document. Returns its new row version.</summary>
    Task<int> VoidAsync(long id, int rowVersion, string reason, ClientWriteScope? scope = null, CancellationToken ct = default);
}

/// <summary>
/// Base for document-header repositories (D6). Saves go through <see cref="BaseRepository{TEntity,TKey}"/>,
/// which refuses changes to posted rows; the only change a posted row accepts is <see cref="VoidAsync"/>.
/// Concrete repositories are registered as <see cref="IVoidableDocument"/> automatically when marked [Scoped].
/// </summary>
public abstract class DocumentRepository<TEntity>(IClientDb db) : BaseRepository<TEntity, long>(db), IVoidableDocument
    where TEntity : class, IPostedDocument
{
    public abstract string DocType { get; }

    /// <summary>
    /// The branch column (D2): a document is voided only from its own branch, the one of this transaction
    /// (<c>app.current_branch_id</c>, D3). Another branch's document answers 404, without saying it exists.
    /// </summary>
    protected virtual string BranchColumn => "branch_id";

    // The acting branch as the transaction knows it; no setting = no row (fails closed).
    private const string ActingBranch = "NULLIF(current_setting('app.current_branch_id', true), '')::bigint";

    public async Task<int> VoidAsync(long id, int rowVersion, string reason, ClientWriteScope? scope = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            AppErrors.Validation(MessageCodes.VoidReasonRequired, field: "reason");
        }

        try
        {
            if (scope is not null)
            {
                return await ExecuteVoidAsync(scope.Transaction, id, rowVersion, reason.Trim(), ct);
            }

            await using var localScope = await Db.BeginWriteAsync(ct);
            var version = await ExecuteVoidAsync(localScope.Transaction, id, rowVersion, reason.Trim(), ct);
            await localScope.CommitAsync(ct);
            return version;
        }
        catch (PostgresException pg) when (PostgresErrorMap.ToAppException(pg) is { } mapped)
        {
            throw mapped;
        }
    }

    private async Task<int> ExecuteVoidAsync(NpgsqlTransaction tx, long id, int rowVersion, string reason, CancellationToken ct)
    {
        var conn = tx.Connection!;

        // Owner check against the database, not the JWT: a role change takes effect on the next request.
        // It reads the same transaction-local user the trigger reads (D3), so both checks agree.
        var isOwner = await conn.ExecuteScalarAsync<bool>(new CommandDefinition($"""
            SELECT EXISTS (
                SELECT 1 FROM core.users
                WHERE id = current_setting('app.current_user_id', true)
                  AND role = '{Roles.Owner}' AND is_active)
            """, transaction: tx, cancellationToken: ct));
        if (!isOwner) AppErrors.Forbidden(MessageCodes.VoidOwnerOnly);

        var current = await conn.QuerySingleOrDefaultAsync<StatusVersion>(new CommandDefinition($"""
            SELECT {DocumentStatusColumn} AS "Status", {RowVersionColumn} AS "Version"
            FROM {TableName} WHERE {KeyColumn} = @Id AND {BranchColumn} = {ActingBranch}
            FOR UPDATE
            """, new { Id = id }, transaction: tx, cancellationToken: ct));

        if (current is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        if (current.Version != rowVersion) AppErrors.Conflict(MessageCodes.ConcurrencyConflict, new { Key = id });
        if (current.Status != DocumentStatus.Posted)
        {
            // VOID: already final. DRAFT: never posted, so it is edited or deleted, not voided.
            AppErrors.Conflict(current.Status == DocumentStatus.Void ? MessageCodes.DocumentPosted : MessageCodes.DocumentNotPosted,
                new { Key = id, current.Status });
        }

        // voided_at / voided_by are set by the trigger from the session, not sent from here.
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition($"""
            UPDATE {TableName}
            SET {DocumentStatusColumn} = '{DocumentStatus.Void}', void_reason = @Reason
            WHERE {KeyColumn} = @Id AND {BranchColumn} = {ActingBranch}
            RETURNING {RowVersionColumn}
            """, new { Id = id, Reason = reason }, transaction: tx, cancellationToken: ct));
    }

    private sealed record StatusVersion(string Status, int Version);
}
