using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Validation;
using Dapper;

namespace CaratFlow.Api.Inventory.Tags;

/// <summary>
/// Status and branch changes of a tag: transfer, removal and the billing claim. Each one changes the tag and
/// appends its stock movement in the SAME transaction, so the ledger and the tags can never disagree.
/// </summary>
[Scoped]
public sealed class TagStockService(TransactionRunner transactions, IClientContext context)
{
    /// <summary>
    /// Billing's claim: marks the tags SOLD inside the INVOICE's own transaction (pass its scope), so a rolled-back
    /// invoice also un-sells them. No endpoint calls this: only billing sets SOLD.
    /// <para>
    /// Why exactly one of two counters wins: the UPDATE's WHERE requires <c>status = 'IN_STOCK'</c>. The second
    /// counter's UPDATE waits for the first one's row lock; once the first commits, PostgreSQL (READ COMMITTED)
    /// re-checks the WHERE against the committed row, finds SOLD, updates nothing, and we answer 409
    /// <c>TAG_NOT_AVAILABLE</c>. If the first rolls back instead, the second finds IN_STOCK and wins.
    /// </para>
    /// Tags are claimed in ascending id order, so two bills sharing two tags take the locks in the same order and
    /// can't deadlock. Only tags of the signed-in branch can be sold.
    /// </summary>
    public async Task<IReadOnlyList<ClaimedTag>> ClaimAsync(
        IReadOnlyCollection<long> tagIds, string refDocType, long refDocId, ClientWriteScope scope, CancellationToken ct = default)
    {
        var conn = scope.Transaction.Connection!;
        var claimed = new List<ClaimedTag>(tagIds.Count);
        foreach (var id in tagIds.Distinct().Order())
        {
            var tag = await conn.QuerySingleOrDefaultAsync<ClaimedTag>(new CommandDefinition("""
                UPDATE inventory.tag SET status = 'SOLD'
                WHERE id = @Id AND branch_id = @Branch AND status = 'IN_STOCK'
                RETURNING id AS "Id", tag_no AS "TagNo", category_id AS "CategoryId", purity_id AS "PurityId",
                          touch_percent AS "TouchPercent", gross_wt AS "GrossWt", stone_wt AS "StoneWt", net_wt AS "NetWt",
                          fine_wt AS "FineWt", making_type AS "MakingType", making_value AS "MakingValue"
                """, new { Id = id, Branch = context.BranchId }, scope.Transaction, cancellationToken: ct));
            if (tag is null)
            {
                var tagNo = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                    "SELECT tag_no FROM inventory.tag WHERE id = @Id", new { Id = id }, scope.Transaction, cancellationToken: ct));
                AppErrors.Conflict(MessageCodes.TagNotAvailable, new { tagNo = tagNo ?? id.ToString() });
            }
            await TagRepository.InsertMovementAsync(scope, tag.Id, MovementTypes.Sale, context.BranchId, null,
                tag.GrossWt, tag.NetWt, tag.FineWt, refDocType: refDocType, refDocId: refDocId, ct: ct);
            claimed.Add(tag);
        }
        return claimed;
    }

    /// <summary>Moves an IN_STOCK tag of this branch to another active branch, in one step (no in-transit state).</summary>
    public async Task<TagMoveResponse> TransferAsync(long id, TagTransferRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (request.RowVersion is null) errors.Add(MessageCodes.ValidationError, "rowVersion");
        if (request.ToBranchId is null) errors.Add(MessageCodes.FieldRequired, "toBranchId");
        errors.ThrowIfAny();

        return await transactions.ExecuteAsync(async (scope, token) =>
        {
            var tag = await LockMovableAsync(id, request.RowVersion!.Value, scope, token);
            var to = request.ToBranchId!.Value;
            var targetOk = to != tag.BranchId && await scope.Transaction.Connection!.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM core.branches WHERE id = @Id AND is_active)", new { Id = to }, scope.Transaction, cancellationToken: token));
            if (!targetOk) AppErrors.Validation(MessageCodes.TransferBranchInvalid, field: "toBranchId");

            var version = await scope.Transaction.Connection!.ExecuteScalarAsync<int>(new CommandDefinition(
                "UPDATE inventory.tag SET branch_id = @To WHERE id = @Id RETURNING row_version",
                new { Id = id, To = to }, scope.Transaction, cancellationToken: token));
            await TagRepository.InsertMovementAsync(scope, id, MovementTypes.Transfer, tag.BranchId, to, tag.GrossWt, tag.NetWt, tag.FineWt, ct: token);
            return new TagMoveResponse(id, version);
        }, ct);
    }

    /// <summary>Takes an IN_STOCK tag out of stock for good (damaged, melted, lost, returned ...). A reason is required.</summary>
    public async Task<TagMoveResponse> RemoveAsync(long id, TagRemoveRequest request, CancellationToken ct)
    {
        var reason = FieldErrors.Clean(request.Reason);
        var errors = new FieldErrors();
        if (request.RowVersion is null) errors.Add(MessageCodes.ValidationError, "rowVersion");
        if (reason is null) errors.Add(MessageCodes.RemoveReasonRequired, "reason");
        errors.MaxLength("reason", reason, 200);
        errors.ThrowIfAny();

        return await transactions.ExecuteAsync(async (scope, token) =>
        {
            var tag = await LockMovableAsync(id, request.RowVersion!.Value, scope, token);
            var version = await scope.Transaction.Connection!.ExecuteScalarAsync<int>(new CommandDefinition(
                "UPDATE inventory.tag SET status = 'REMOVED', removed_reason = @Reason WHERE id = @Id RETURNING row_version",
                new { Id = id, Reason = reason }, scope.Transaction, cancellationToken: token));
            await TagRepository.InsertMovementAsync(scope, id, MovementTypes.Remove, tag.BranchId, null,
                tag.GrossWt, tag.NetWt, tag.FineWt, reason: reason, ct: token);
            return new TagMoveResponse(id, version);
        }, ct);
    }

    /// <summary>This branch's tag, locked, IN_STOCK and still at the version the user saw (D4).</summary>
    private async Task<Tag> LockMovableAsync(long id, int rowVersion, ClientWriteScope scope, CancellationToken ct)
    {
        var tag = await TagRepository.GetForUpdateAsync(id, context.BranchId, scope, ct);
        if (tag is null) AppErrors.NotFound(MessageCodes.TagNotFound, new { Id = id });
        if (tag.Status != TagStatus.InStock) AppErrors.Conflict(MessageCodes.TagNotEditable, new { tag.TagNo, tag.Status });
        if (tag.RowVersion != rowVersion) AppErrors.Conflict(MessageCodes.ConcurrencyConflict, new { Key = id });
        return tag;
    }
}
