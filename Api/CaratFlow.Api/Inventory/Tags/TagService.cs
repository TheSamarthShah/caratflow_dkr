using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Inventory.Masters;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Inventory.Tags;

/// <summary>
/// Tag entry and edit. One save = the tag, its stones, its HUIDs and its stock movement, in ONE transaction:
/// all of it is stored or none of it. The server computes every weight (<see cref="TagWeights"/>) and refuses
/// a different value from the screen. Only IN_STOCK tags of the signed-in branch can be edited (D2).
/// </summary>
[Scoped]
public sealed partial class TagService(
    TagRepository tags,
    TagStoneRepository stones,
    TagHuidRepository huids,
    TagQueries queries,
    TransactionRunner transactions,
    IClientContext context,
    IUserAccessService access,
    TimeProvider clock)
{
    public async Task<TagDto> GetAsync(long? id, string? tagNo, CancellationToken ct)
    {
        var user = await access.GetAsync(ct);
        var tag = await queries.GetAsync(id, tagNo, context.BranchId, user.Has(Permissions.StockViewCost), user.Has(Permissions.StockCountView), ct);
        if (tag is null) AppErrors.NotFound(MessageCodes.TagNotFound, new { Id = id, TagNo = tagNo });
        return tag;
    }

    public async Task<(StockListResponse Response, PaginationMeta Meta)> ListAsync(GridQueryRequest query, CancellationToken ct)
    {
        var withCost = (await access.GetAsync(ct)).Has(Permissions.StockViewCost);
        return await queries.ListPageAsync(query, context.BranchId, withCost, ct);
    }

    public async Task<TagSaveResponse> SaveAsync(TagSaveRequest request, CancellationToken ct)
    {
        var h = request.Header;
        if (h is null) { AppErrors.Validation(MessageCodes.FieldRequired, field: "header"); return default!; }
        var stoneChanges = request.Stones ?? new SaveObj<TagStoneInput>();
        var huidChanges = request.Huids ?? new SaveObj<TagHuidInput>();
        var isAdd = h.Id is null;
        var user = await access.GetAsync(ct);
        var withCost = user.Has(Permissions.StockViewCost);
        if (isAdd && h.PurchaseLineId is not null) await access.RequireAsync(Permissions.PurchaseEdit, field: "header.purchaseLineId", ct);

        // 1. Input checks that need no database: every error at once (FieldErrors), nothing rounded.
        var errors = new FieldErrors();
        if (!isAdd && h.RowVersion is null) errors.Add(MessageCodes.ValidationError, "header.rowVersion");
        if (isAdd && (stoneChanges.Update.Count + stoneChanges.Delete.Count + huidChanges.Update.Count + huidChanges.Delete.Count) > 0)
            errors.Add(MessageCodes.ValidationError, "header.id"); // a new tag has no stored lines to change
        var (makingType, huidPaths) = CheckInputs(errors, h, stoneChanges, huidChanges, withCost);
        errors.ThrowIfAny();

        // A repeat of a new piece's save (its answer was lost): the tag it stored, nothing written again.
        var saveKey = isAdd && h.SaveKey is { } k && k != Guid.Empty ? k : (Guid?)null;
        if (saveKey is { } key && await AlreadySavedAsync(key, withCost, user.Has(Permissions.StockCountView), ct) is { } stored) return stored;

        try
        {
            var (tagId, hasHuid) = await transactions.ExecuteAsync(
                (scope, token) => SaveInTransactionAsync(h, makingType!, stoneChanges, huidChanges, huidPaths, isAdd, withCost, saveKey, scope, token), ct);
            var saved = await queries.GetAsync(tagId, null, context.BranchId, withCost, user.Has(Permissions.StockCountView), ct);
            return new TagSaveResponse(saved!, hasHuid ? [] : [MessageCodes.HuidMissing]);
        }
        // Two counters saving the same HUID at the same moment: both passed the pre-check, the partial unique
        // index stops the second when the first commits.
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation && pg.ConstraintName == "ux_tag_huid_in_stock")
        {
            AppErrors.Validation(MessageCodes.HuidDuplicate, field: "huids", new { tagNo = "—" });
            throw; // unreachable
        }
        // Two equal saves of the same new piece at the same moment: the other one committed first (a tag is never
        // deleted), so answer that one.
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation && pg.ConstraintName == SaveKeyIndex)
        {
            return (await AlreadySavedAsync(saveKey!.Value, withCost, user.Has(Permissions.StockCountView), ct))!;
        }
    }

    /// <summary>The unique index of migration 121.</summary>
    private const string SaveKeyIndex = "ux_tag_save_key";

    private async Task<TagSaveResponse?> AlreadySavedAsync(Guid key, bool withCost, bool withLabels, CancellationToken ct)
    {
        var found = await tags.FindBySaveKeyAsync(key, ct);
        if (found is null) return null;
        // Now at another branch (transferred since): not shown here (D2).
        if (found.Value.BranchId != context.BranchId) AppErrors.Conflict(MessageCodes.TagSaveKeyOtherBranch);
        var saved = await queries.GetAsync(found.Value.Id, null, context.BranchId, withCost, withLabels, ct);
        return new TagSaveResponse(saved!, saved!.Huids.Count > 0 ? [] : [MessageCodes.HuidMissing]);
    }

    private async Task<(long TagId, bool HasHuid)> SaveInTransactionAsync(
        TagHeaderInput h, string makingType, SaveObj<TagStoneInput> stoneChanges, SaveObj<TagHuidInput> huidChanges,
        Dictionary<string, List<string>> huidPaths, bool isAdd, bool withCost, Guid? saveKey, ClientWriteScope scope, CancellationToken ct)
    {
        var conn = scope.Transaction.Connection!;
        var tx = scope.Transaction;
        var branchId = context.BranchId;

        // 2. The stored tag (locked) when editing: this branch's, IN_STOCK, not changed by someone else.
        Tag? stored = null;
        List<TagStone> storedStones = [];
        List<TagHuid> storedHuids = [];
        if (!isAdd)
        {
            stored = await TagRepository.GetForUpdateAsync(h.Id!.Value, branchId, scope, ct);
            if (stored is null) AppErrors.NotFound(MessageCodes.TagNotFound, new { h.Id });
            if (stored.Status != TagStatus.InStock) AppErrors.Conflict(MessageCodes.TagNotEditable, new { stored.TagNo, stored.Status });
            if (stored.RowVersion != h.RowVersion) AppErrors.Conflict(MessageCodes.ConcurrencyConflict, new { Key = stored.Id });
            storedStones = await TagStoneRepository.ForTagAsync(stored.Id, scope, ct);
            storedHuids = await TagHuidRepository.ForTagAsync(stored.Id, scope, ct);
        }

        // A new piece of a purchase bill (D27), or an edit of one: category, purity, supplier and cost are the bill's.
        PurchaseLineRow? billLine = null;
        if (isAdd && h.PurchaseLineId is { } lineId)
        {
            billLine = await TagRepository.PurchaseLineAsync(lineId, branchId, scope, ct);
            if (billLine is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = lineId });
            if (billLine.Closed) AppErrors.Conflict(MessageCodes.PurchaseLineClosed);
            if (billLine.PiecesLeft <= 0) AppErrors.Conflict(MessageCodes.PurchaseLineFull);
        }
        var fromBill = billLine is not null || stored?.PurchaseLineId is not null;
        var supplierId = billLine?.SupplierId ?? (fromBill ? stored!.SupplierId : h.SupplierId);

        // 3. Masters. FOR SHARE: a concurrent change of this purity's touch (or this category's metal) waits for our
        //    commit and then sees our tag, so migration 110's in-use guard refuses it; it can't slip in between.
        var errors = new FieldErrors();
        var category = await conn.QuerySingleOrDefaultAsync<(string MetalType, string TagPrefix, bool IsActive)?>(new CommandDefinition(
            "SELECT metal_type, tag_prefix, is_active FROM inventory.item_category WHERE id = @Id FOR SHARE",
            new { Id = h.CategoryId }, tx, cancellationToken: ct));
        var purity = await conn.QuerySingleOrDefaultAsync<(string MetalType, decimal TouchPercent, bool IsActive)?>(new CommandDefinition(
            "SELECT metal_type, touch_percent, is_active FROM core.metal_purities WHERE id = @Id FOR SHARE",
            new { Id = h.PurityId }, tx, cancellationToken: ct));
        CheckMasters(errors, category, purity,
            // Bought while it was active: a piece on the bill may still be tagged.
            keepsCategory: (stored?.CategoryId ?? billLine?.CategoryId) == h.CategoryId, keepsPurity: (stored?.PurityId ?? billLine?.PurityId) == h.PurityId);
        if (fromBill && ((stored?.CategoryId ?? billLine!.CategoryId) != h.CategoryId || (stored?.PurityId ?? billLine!.PurityId) != h.PurityId))
            errors.Add(MessageCodes.PurchaseTagMismatch, "header.categoryId");
        if (!fromBill && supplierId is not null && supplierId != stored?.SupplierId)
        {
            var supplierOk = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                $"SELECT EXISTS (SELECT 1 FROM core.parties WHERE id = @Id AND {TagRepository.SupplierRule})", new { Id = supplierId, Branch = branchId }, tx, cancellationToken: ct));
            if (!supplierOk) errors.Add(MessageCodes.SupplierNotFound, "header.supplierId");
        }

        // 4. Stones: stored lines + this save's changes = the tag's lines after the save. Weights per line.
        var activeStoneTypes = (await conn.QueryAsync<long>(new CommandDefinition(
            "SELECT id FROM inventory.stone_type WHERE id = ANY(@Ids) AND is_active",
            new { Ids = stoneChanges.Add.Concat(stoneChanges.Update).Select(s => s.StoneTypeId ?? 0).Distinct().ToArray() },
            tx, cancellationToken: ct))).ToHashSet();
        var finalStones = storedStones.ToDictionary(s => s.Id);
        var stoneSave = new SaveObj<TagStone>();
        for (var i = 0; i < stoneChanges.Delete.Count; i++)
        {
            var d = stoneChanges.Delete[i];
            if (d.Id is not { } id || !finalStones.Remove(id, out var gone)) { errors.Add(MessageCodes.ValidationError, $"stones.delete[{i}]"); continue; }
            gone.RowVersion = d.RowVersion;
            stoneSave.Delete.Add(gone);
        }
        for (var i = 0; i < stoneChanges.Update.Count; i++)
        {
            var u = stoneChanges.Update[i];
            if (u.Id is not { } id || !finalStones.TryGetValue(id, out var old)) { errors.Add(MessageCodes.ValidationError, $"stones.update[{i}]"); continue; }
            var line = BuildStone(errors, $"stones.update[{i}]", u, activeStoneTypes, old.StoneTypeId);
            line.Id = id; line.TagId = old.TagId; line.LineNo = old.LineNo; line.RowVersion = u.RowVersion;
            finalStones[id] = line;
            stoneSave.Update.Add(line);
        }
        var nextLine = (short)(storedStones.Count == 0 ? 1 : storedStones.Max(s => s.LineNo) + 1);
        var added = new List<TagStone>();
        for (var i = 0; i < stoneChanges.Add.Count; i++)
        {
            var line = BuildStone(errors, $"stones.add[{i}]", stoneChanges.Add[i], activeStoneTypes, keptTypeId: null);
            line.LineNo = nextLine++;
            added.Add(line);
            stoneSave.Add.Add(line);
        }

        // 5. Tag weights: stone = sum of the ROUNDED line grams; net exact; fine rounded once (TagWeights).
        var gross = h.GrossWt!.Value;
        var touch = purity?.TouchPercent ?? 0m;
        var (stoneWt, netWt, fineWt) = CheckWeights(
            errors, h, finalStones.Values.Select(s => s.WeightG).Concat(added.Select(s => s.WeightG)), purity?.TouchPercent);

        if (billLine is not null && netWt > billLine.NetWtLeft + billLine.Tolerance)
            errors.Add(MessageCodes.PurchaseWeightOver, "header.grossWt", new { left = Math.Max(billLine.NetWtLeft, 0m) });

        // 6. HUIDs: the tag's set after this save; none of them on another IN_STOCK tag.
        var finalHuids = storedHuids.ToDictionary(x => x.Id);
        var huidSave = new SaveObj<TagHuid>();
        for (var i = 0; i < huidChanges.Delete.Count; i++)
        {
            var d = huidChanges.Delete[i];
            if (d.Id is not { } id || !finalHuids.Remove(id, out var gone)) { errors.Add(MessageCodes.ValidationError, $"huids.delete[{i}]"); continue; }
            gone.RowVersion = d.RowVersion;
            huidSave.Delete.Add(gone);
        }
        for (var i = 0; i < huidChanges.Update.Count; i++)
        {
            var u = huidChanges.Update[i];
            if (u.Id is not { } id || !finalHuids.TryGetValue(id, out var old)) { errors.Add(MessageCodes.ValidationError, $"huids.update[{i}]"); continue; }
            var row = new TagHuid { Id = id, TagId = old.TagId, Huid = NormalizeHuid(u.Huid), RowVersion = u.RowVersion };
            finalHuids[id] = row;
            huidSave.Update.Add(row);
        }
        foreach (var a in huidChanges.Add) huidSave.Add.Add(new TagHuid { Huid = NormalizeHuid(a.Huid) });
        var allHuids = finalHuids.Values.Select(x => x.Huid).Concat(huidSave.Add.Select(x => x.Huid)).ToList();
        foreach (var dup in allHuids.GroupBy(x => x).Where(g => g.Count() > 1))
            foreach (var path in huidPaths.GetValueOrDefault(dup.Key, []))
                errors.Add(MessageCodes.HuidDuplicate, path, new { tagNo = stored?.TagNo ?? "—" });
        var elsewhere = await TagHuidRepository.InStockElsewhereAsync(allHuids, stored?.Id, scope, ct);
        foreach (var (huid, otherTagNo) in elsewhere)
            foreach (var path in huidPaths.GetValueOrDefault(huid, []))
                errors.Add(MessageCodes.HuidDuplicate, path, new { tagNo = otherTagNo });

        errors.ThrowIfAny(); // throwing rolls the transaction back

        // 7. Write. The tag number is taken LAST before the insert, so the series row stays locked only briefly.
        var tag = new Tag
        {
            Id = stored?.Id ?? 0,
            CategoryId = h.CategoryId!.Value,
            PurityId = h.PurityId!.Value,
            TouchPercent = touch,
            GrossWt = gross,
            StoneWt = stoneWt,
            NetWt = netWt,
            FineWt = fineWt,
            MakingType = makingType,
            MakingValue = h.MakingValue!.Value,
            SupplierId = supplierId,
            // Without stock.viewCost the user never saw the cost: keep the stored value, ignore what was sent.
            // From a bill: its share of the line, worked out by trigger 132 under the line's lock.
            CostAmount = withCost && !fromBill ? h.CostAmount : stored?.CostAmount,
            ReceivedOn = h.ReceivedOn ?? stored?.ReceivedOn ?? clock.TodayIst(),
            Remarks = FieldErrors.Clean(h.Remarks),
            RowVersion = h.RowVersion,
            SaveKey = saveKey,
            PurchaseLineId = isAdd ? h.PurchaseLineId : stored!.PurchaseLineId,
        };

        if (isAdd)
        {
            tag.BranchId = branchId;
            tag.Status = TagStatus.InStock;
            tag.TagNo = await TagRepository.NextTagNoAsync(category!.Value.TagPrefix, scope, ct);
            var insert = new SaveObj<Tag>();
            insert.Add.Add(tag);
            tag.Id = (await tags.SaveAsync(insert, scope, ct)).InsertedKeys[0];
        }
        else
        {
            tag.TagNo = stored!.TagNo;
            tag.BranchId = stored.BranchId;
            // Always update the header, even when only a stone line or a HUID changed. It does two jobs: the D4
            // row_version check, and moving row_version on EVERY edit. Billing's claim (TagStockService.ClaimAsync)
            // refuses a tag whose row_version moved since the counter priced it; a stone rate change alters the
            // price without touching a header column. A "skip unchanged header" optimisation would let a bill sell
            // at the old price. Guarded by SalesInvoiceTests.A_stone_rate_edit_moves_the_tag_row_version.
            var update = new SaveObj<Tag>();
            update.Update.Add(tag);
            await tags.SaveAsync(update, scope, ct);
        }

        foreach (var s in stoneSave.Add) s.TagId = tag.Id;
        foreach (var x in huidSave.Add) x.TagId = tag.Id;
        await stones.SaveAsync(stoneSave, scope, ct);
        await huids.SaveAsync(huidSave, scope, ct);

        // 8. The ledger, in the same transaction: an entry, or (edit) a weight correction as new minus old.
        if (isAdd)
        {
            await TagRepository.InsertMovementAsync(scope, tag.Id, MovementTypes.Entry, null, branchId, gross, netWt, fineWt, ct: ct);
        }
        else if (gross != stored!.GrossWt || netWt != stored.NetWt || fineWt != stored.FineWt)
        {
            await TagRepository.InsertMovementAsync(scope, tag.Id, MovementTypes.Adjust, branchId, branchId,
                gross - stored.GrossWt, netWt - stored.NetWt, fineWt - stored.FineWt, ct: ct);
        }

        return (tag.Id, allHuids.Count > 0);
    }

    // ---- The rules of one tag, without database or transaction. Shared with the stock import (D25): one copy only. ----

    /// <summary>What can be checked without the database. Returns the making type as stored and each HUID's paths.</summary>
    internal static (string? MakingType, Dictionary<string, List<string>> HuidPaths) CheckInputs(
        FieldErrors errors, TagHeaderInput h, SaveObj<TagStoneInput> stones, SaveObj<TagHuidInput> huids, bool withCost)
    {
        var makingType = FieldErrors.Clean(h.MakingType)?.ToUpperInvariant();
        if (h.CategoryId is null) errors.Add(MessageCodes.FieldRequired, "header.categoryId");
        if (h.PurityId is null) errors.Add(MessageCodes.FieldRequired, "header.purityId");
        Weight(errors, "header.grossWt", h.GrossWt, required: true);
        Making.Validate(errors, "header.makingType", "header.makingValue", makingType, h.MakingValue);
        if (withCost) errors.Decimal("header.costAmount", h.CostAmount, precision: 14, scale: 2);
        errors.MaxLength("header.remarks", FieldErrors.Clean(h.Remarks), 500);
        CheckStoneInputs(errors, stones);
        return (makingType, CheckHuidInputs(errors, huids));
    }

    /// <summary>Category and purity exist, are active (or already on this tag) and are of one metal.</summary>
    internal static void CheckMasters(
        FieldErrors errors, (string MetalType, string TagPrefix, bool IsActive)? category,
        (string MetalType, decimal TouchPercent, bool IsActive)? purity, bool keepsCategory, bool keepsPurity)
    {
        if (category is not { } cat || (!cat.IsActive && !keepsCategory))
            errors.Add(MessageCodes.CategoryNotFound, "header.categoryId");
        if (purity is not { } pur || (!pur.IsActive && !keepsPurity))
            errors.Add(MessageCodes.PurityNotFound, "header.purityId");
        else if (category is { } c && c.MetalType != pur.MetalType)
            errors.Add(MessageCodes.PurityMetalMismatch, "header.purityId", new { metal = c.MetalType });
    }

    /// <summary>The tag's weights from its rounded stone grams; what the caller sent must be the same.</summary>
    internal static (decimal StoneWt, decimal NetWt, decimal FineWt) CheckWeights(
        FieldErrors errors, TagHeaderInput h, IEnumerable<decimal> lineGrams, decimal? touch)
    {
        var stoneWt = TagWeights.StoneWeight(lineGrams);
        var netWt = TagWeights.Net(h.GrossWt!.Value, stoneWt);
        var fineWt = TagWeights.Fine(netWt, touch ?? 0m);
        if (netWt <= 0) errors.Add(MessageCodes.NetWeightNotPositive, "header.grossWt");
        Expect(errors, "header.stoneWt", h.StoneWt, stoneWt);
        Expect(errors, "header.netWt", h.NetWt, netWt);
        if (touch is not null) Expect(errors, "header.fineWt", h.FineWt, fineWt);
        return (stoneWt, netWt, fineWt);
    }

    /// <summary>A stone line with its server-computed grams and amount. Checks the screen's values against them.</summary>
    internal static TagStone BuildStone(FieldErrors errors, string path, TagStoneInput s, HashSet<long> activeTypes, long? keptTypeId)
    {
        // An inactive stone type may stay on a line that already had it, but not be picked anew.
        if (s.StoneTypeId is { } typeId && !activeTypes.Contains(typeId) && typeId != keptTypeId)
            errors.Add(MessageCodes.StoneTypeNotFound, $"{path}.stoneTypeId");

        var unit = FieldErrors.Clean(s.WeightUnit)?.ToUpperInvariant() ?? "";
        var weight = s.Weight ?? 0m;
        var grams = TagWeights.LineGrams(weight, unit);
        Expect(errors, $"{path}.weightG", s.WeightG, grams);

        var amount = TagWeights.LineAmount(weight, s.Rate);
        if (amount is { } expected && s.Amount is { } sent && sent != expected)
            errors.Add(MessageCodes.StoneAmountMismatch, $"{path}.amount", new { expected });

        return new TagStone
        {
            StoneTypeId = s.StoneTypeId ?? 0,
            Pieces = s.Pieces ?? 0,
            Weight = weight,
            WeightUnit = unit,
            WeightG = grams,
            Rate = s.Rate,
            Amount = amount ?? s.Amount ?? 0m,
        };
    }

    /// <summary>Checks the grids' input before any database work (paths as the screen routes them).</summary>
    private static void CheckStoneInputs(FieldErrors errors, SaveObj<TagStoneInput> changes)
    {
        foreach (var (list, items) in new[] { ("add", changes.Add), ("update", changes.Update) })
        {
            for (var i = 0; i < items.Count; i++)
            {
                var s = items[i];
                var path = $"stones.{list}[{i}]";
                if (list == "update" && (s.Id is null || s.RowVersion is null)) errors.Add(MessageCodes.ValidationError, $"{path}.id");
                if (s.StoneTypeId is null) errors.Add(MessageCodes.FieldRequired, $"{path}.stoneTypeId");
                if (s.Pieces is null) errors.Add(MessageCodes.FieldRequired, $"{path}.pieces");
                else if (s.Pieces <= 0) errors.Add(MessageCodes.ValueMustBePositive, $"{path}.pieces");
                Weight(errors, $"{path}.weight", s.Weight, required: true);
                if (!StoneUnits.All.Contains(FieldErrors.Clean(s.WeightUnit)?.ToUpperInvariant() ?? ""))
                    errors.Add(MessageCodes.FieldRequired, $"{path}.weightUnit");
                errors.Decimal($"{path}.rate", s.Rate, precision: 12, scale: 4);
                errors.Decimal($"{path}.amount", s.Amount, precision: 14, scale: 2);
            }
        }
        for (var i = 0; i < changes.Delete.Count; i++)
            if (changes.Delete[i].Id is null || changes.Delete[i].RowVersion is null) errors.Add(MessageCodes.ValidationError, $"stones.delete[{i}]");
    }

    /// <summary>Checks HUID format; returns each (normalised) HUID's paths in this request, for later messages.</summary>
    private static Dictionary<string, List<string>> CheckHuidInputs(FieldErrors errors, SaveObj<TagHuidInput> changes)
    {
        var paths = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (list, items) in new[] { ("add", changes.Add), ("update", changes.Update) })
        {
            for (var i = 0; i < items.Count; i++)
            {
                var path = $"huids.{list}[{i}].huid";
                if (list == "update" && (items[i].Id is null || items[i].RowVersion is null)) errors.Add(MessageCodes.ValidationError, path);
                var huid = NormalizeHuid(items[i].Huid);
                if (!HuidPattern().IsMatch(huid)) { errors.Add(MessageCodes.HuidInvalid, path); continue; }
                if (!paths.TryGetValue(huid, out var at)) paths[huid] = at = [];
                at.Add(path);
            }
        }
        for (var i = 0; i < changes.Delete.Count; i++)
            if (changes.Delete[i].Id is null || changes.Delete[i].RowVersion is null) errors.Add(MessageCodes.ValidationError, $"huids.delete[{i}]");
        return paths;
    }

    /// <summary>A weight the user typed: grams, more than 0, at most 3 decimals (refused, never rounded).</summary>
    private static void Weight(FieldErrors errors, string field, decimal? value, bool required)
    {
        if (value is null) { if (required) errors.Add(MessageCodes.FieldRequired, field); return; }
        if (value <= 0) errors.Add(MessageCodes.ValueMustBePositive, field);
        else errors.Decimal(field, value, precision: 12, scale: 3);
    }

    /// <summary>A calculated value the screen sent: absent is fine, different is refused with the server's value.</summary>
    private static void Expect(FieldErrors errors, string field, decimal? sent, decimal expected)
    {
        if (sent is { } s && s != expected) errors.Add(MessageCodes.WeightMismatch, field, new { expected });
    }

    internal static string NormalizeHuid(string? huid) => FieldErrors.Clean(huid)?.ToUpperInvariant() ?? "";

    /// <summary>Six letters or digits. Only the format: what the law requires of whom is not encoded here.</summary>
    [GeneratedRegex("^[A-Z0-9]{6}$")]
    private static partial Regex HuidPattern();
}
