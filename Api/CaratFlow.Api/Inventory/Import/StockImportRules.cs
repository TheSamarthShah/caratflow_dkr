using System.Globalization;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Inventory.Tags;

namespace CaratFlow.Api.Inventory.Import;

public sealed record CategoryRef(
    long Id, string Code, string Name, string MetalType, string TagPrefix, string? DefaultMakingType, decimal? DefaultMakingValue, bool IsActive);
public sealed record PurityRef(long Id, string Code, string MetalType, decimal TouchPercent, bool IsActive);
public sealed record StoneTypeRef(long Id, string Code, bool IsActive);
/// <summary>The grouping of "looks like a piece already in stock".</summary>
public readonly record struct Lookalike(long CategoryId, long PurityId, decimal GrossWt, decimal StoneWt);

/// <summary>What the database knows about the file's rows, read in one go.</summary>
public sealed class ImportRefs
{
    public required IReadOnlyList<CategoryRef> Categories { get; init; }
    public required IReadOnlyDictionary<string, PurityRef> Purities { get; init; }
    public required IReadOnlyDictionary<string, StoneTypeRef> StoneTypes { get; init; }
    public required IReadOnlyDictionary<string, long> Suppliers { get; init; }
    public required IReadOnlySet<string> UsedTagNos { get; init; }
    public required IReadOnlyDictionary<string, string> HuidsInStock { get; init; }

    /// <summary>By code, else by the exact name when only one ACTIVE category has it. Two with that name: nobody can know.</summary>
    public (CategoryRef? Category, bool Ambiguous) Category(string? text)
    {
        if (text is null) return (null, false);
        if (Categories.FirstOrDefault(c => c.Code.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } byCode) return (byCode, false);
        var byName = Categories.Where(c => c.IsActive && c.Name.Trim().Equals(text, StringComparison.OrdinalIgnoreCase)).ToList();
        return byName.Count == 1 ? (byName[0], false) : (null, byName.Count > 1);
    }
}

/// <summary>A row ready to be written. <c>Tag.TagNo</c> is empty until our counter gives a number.</summary>
public sealed record PlannedPiece(int Row, Tag Tag, string PurityCode, string MetalType, string TagPrefix, IReadOnlyList<TagStone> Stones, IReadOnlyList<string> Huids,
    bool MakingFromCategory, bool NoDate);

/// <summary>
/// The rows against the rules. Each row becomes the input the tag screen would send and goes through the tag screen's own
/// checks (<see cref="TagService.CheckInputs"/>, <see cref="TagService.CheckMasters"/>, <see cref="TagService.BuildStone"/>,
/// <see cref="TagService.CheckWeights"/>); only what needs the whole file (the same number twice) is added here.
/// Pure: the check and the import run exactly this.
/// </summary>
public static class StockImportRules
{
    public static (List<PlannedPiece> Pieces, List<RawProblem> Problems) Apply(StockImportFile file, ImportRefs refs, bool withCost, DateOnly today, long branchId)
    {
        var problems = new List<RawProblem>();
        var tagNoRows = Occurrences(file.Rows, r => r.TagNo is null ? [] : [r.TagNo]);
        var huidRows = Occurrences(file.Rows, r => r.Huids);
        var activeStoneTypes = refs.StoneTypes.Values.Where(s => s.IsActive).Select(s => s.Id).ToHashSet();
        var pieces = new List<PlannedPiece>(file.Rows.Count);
        foreach (var row in file.Rows)
        {
            if (ApplyRow(row, refs, activeStoneTypes, tagNoRows, huidRows, withCost, today, branchId, problems) is { } piece) pieces.Add(piece);
        }
        return (pieces, problems);
    }

    /// <summary>Every row as understood, in file order: same hash, same import (D25).</summary>
    public static string Fingerprint(IEnumerable<PlannedPiece> pieces) => StockImportFile.Hash(pieces.Select(p =>
    {
        var t = p.Tag;
        return string.Join('\u001f',
        [
            Id(t.BranchId), t.TagNo, Id(t.CategoryId), p.TagPrefix, Id(t.PurityId), StockImportFile.Text(t.TouchPercent), StockImportFile.Text(t.GrossWt),
            StockImportFile.Text(t.StoneWt), StockImportFile.Text(t.NetWt), StockImportFile.Text(t.FineWt), t.MakingType, StockImportFile.Text(t.MakingValue),
            t.SupplierId is { } s ? Id(s) : null, StockImportFile.Text(t.CostAmount), t.ReceivedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            t.Remarks, string.Join(' ', p.Huids),
            .. p.Stones.SelectMany(x => new[]
                { Id(x.StoneTypeId), Id(x.Pieces), StockImportFile.Text(x.Weight), x.WeightUnit, StockImportFile.Text(x.WeightG), StockImportFile.Text(x.Rate), StockImportFile.Text(x.Amount) }),
        ]);
    }));

    private static string Id(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static PlannedPiece? ApplyRow(ImportRow row, ImportRefs refs, HashSet<long> activeStoneTypes, Dictionary<string, List<int>> tagNoRows,
        Dictionary<string, List<int>> huidRows, bool withCost, DateOnly today, long branchId, List<RawProblem> problems)
    {
        // -1 = "something is written there, but we don't know it": the tag rules then say NOT_FOUND instead of REQUIRED.
        const long unknown = -1;
        var (category, ambiguous) = refs.Category(row.Category);
        var purity = row.Purity is null ? null : refs.Purities.GetValueOrDefault(row.Purity.ToUpperInvariant());
        if (ambiguous) Report("category", ImportCodes.CategoryAmbiguous, new { value = StockImportFile.Cut(row.Category) });

        long? supplierId = null;
        if (row.Supplier is { } supplier)
        {
            if (refs.Suppliers.TryGetValue(supplier.ToUpperInvariant(), out var id)) supplierId = id;
            else Report("supplier", ImportCodes.SupplierUnknown, new { value = StockImportFile.Cut(supplier) });
        }

        // Both empty: the category's default, which the tag screen fills in too when a category is picked.
        var fromCategory = !row.Cells.ContainsKey("making_type") && !row.Cells.ContainsKey("making_value") && category?.DefaultMakingType is not null;
        var header = new TagHeaderInput(null, null, row.Category is null ? null : category?.Id ?? unknown, row.Purity is null ? null : purity?.Id ?? unknown,
            row.GrossWt, row.StoneWt, row.NetWt, row.FineWt, fromCategory ? category!.DefaultMakingType : row.MakingType,
            fromCategory ? category!.DefaultMakingValue : row.MakingValue, supplierId, row.Cost, row.ReceivedOn ?? today, row.Remarks);
        var stones = new SaveObj<TagStoneInput>();
        foreach (var s in row.Stones)
        {
            long? type = s.Type is null ? null : refs.StoneTypes.GetValueOrDefault(s.Type.ToUpperInvariant())?.Id ?? unknown;
            stones.Add.Add(new TagStoneInput(null, null, type, s.Pieces, s.Weight, s.Unit, null, s.Rate, s.Amount));
        }
        var huids = new SaveObj<TagHuidInput>();
        foreach (var h in row.Huids) huids.Add.Add(new TagHuidInput(null, null, h));

        var errors = new FieldErrors();
        var (makingType, _) = TagService.CheckInputs(errors, header, stones, huids, withCost);
        TagService.CheckMasters(errors,
            category is null ? null : (category.MetalType, category.TagPrefix, category.IsActive),
            purity is null ? null : (purity.MetalType, purity.TouchPercent, purity.IsActive), keepsCategory: false, keepsPurity: false);

        // Everything wrong with the row at once: the weights are also worked out beside a wrong supplier or making. Only a
        // gross weight or a stone cell that can't be used stops them, or one mistake would give three messages.
        var bad = row.BadColumns.Concat(errors.Details.Select(e => Column(e.Field!, row))).ToHashSet(StringComparer.Ordinal);
        var lines = new List<TagStone>();
        for (var i = 0; i < stones.Add.Count; i++)
        {
            // Without a usable weight, weight × rate says nothing about the amount.
            var stone = bad.Contains($"stone{row.Stones[i].Group}_weight") ? stones.Add[i] with { Amount = null } : stones.Add[i];
            var line = TagService.BuildStone(errors, $"stones.add[{i}]", stone, activeStoneTypes, keptTypeId: null);
            line.LineNo = (short)(i + 1);
            lines.Add(line);
        }
        var weights = (StoneWt: 0m, NetWt: 0m, FineWt: 0m);
        if (row.GrossWt is not null && !bad.Contains("gross_wt") && !bad.Any(c => c.StartsWith("stone", StringComparison.Ordinal) && c != "stone_wt"))
            weights = TagService.CheckWeights(errors, header, lines.Select(l => l.WeightG), purity?.TouchPercent);
        foreach (var error in errors.Details) ReportRule(error);

        // The whole file and the stock.
        if (row.TagNo is { } no)
        {
            if (Other(tagNoRows[no], row.No) is { } twin) Report("tag_no", ImportCodes.Twice, new { row = twin });
            else if (refs.UsedTagNos.Contains(no)) Report("tag_no", ImportCodes.TagNoUsed);
        }
        foreach (var huid in row.Huids.Distinct(StringComparer.Ordinal))
        {
            if (Other(huidRows[huid], row.No) is { } twin) Report("huid", ImportCodes.Twice, new { row = twin });
            else if (refs.HuidsInStock.TryGetValue(huid, out var tagNo)) Report("huid", MessageCodes.HuidDuplicate, new { tagNo });
        }
        if (row.BadColumns.Count > 0) return null;

        return new PlannedPiece(row.No, new Tag
        {
            TagNo = row.TagNo ?? "", BranchId = branchId, CategoryId = category!.Id, PurityId = purity!.Id, TouchPercent = purity.TouchPercent,
            GrossWt = header.GrossWt!.Value, StoneWt = weights.StoneWt, NetWt = weights.NetWt, FineWt = weights.FineWt,
            MakingType = makingType!, MakingValue = header.MakingValue!.Value, SupplierId = supplierId, CostAmount = withCost ? row.Cost : null,
            Status = TagStatus.InStock, ReceivedOn = header.ReceivedOn!.Value, Remarks = FieldErrors.Clean(row.Remarks),
        }, purity.Code, purity.MetalType, category.TagPrefix, lines, row.Huids, fromCategory, row.ReceivedOn is null);

        void Report(string column, string code, object? parameters = null)
        {
            if (row.BadColumns.Add(column)) problems.Add(new(row.No, column, StockImportFile.Cut(row.Cells.GetValueOrDefault(column)), code, parameters));
        }

        void ReportRule(AppErrorDetail error)
        {
            var column = Column(error.Field!, row);
            // An empty making is the category's; without a usable category that is one mistake, not two.
            if (column is "making_type" or "making_value" && category is not { IsActive: true }
                && !row.Cells.ContainsKey("making_type") && !row.Cells.ContainsKey("making_value")) return;
            var value = new { value = StockImportFile.Cut(row.Cells.GetValueOrDefault(column)) };
            switch (error.MessageCode)
            {
                case MessageCodes.CategoryNotFound: if (row.Category is not null) Report(column, ImportCodes.CategoryUnknown, value); break;
                case MessageCodes.PurityNotFound: if (row.Purity is not null) Report(column, ImportCodes.PurityUnknown, value); break;
                case MessageCodes.StoneTypeNotFound: Report(column, ImportCodes.StoneTypeUnknown, value); break;
                case MessageCodes.WeightMismatch: Report(column, ImportCodes.WeightDiffers, error.Parameters); break;
                default: Report(column, error.MessageCode, error.Parameters); break;
            }
        }
    }

    /// <summary>The other row with the same value: the first one, or for the first one the next. The same row twice names itself.</summary>
    private static int? Other(List<int> rows, int mine) => rows.Count < 2 ? null : rows[0] == mine ? rows[1] : rows[0];

    private static Dictionary<string, List<int>> Occurrences(IEnumerable<ImportRow> rows, Func<ImportRow, IEnumerable<string>> values)
    {
        var found = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var row in rows)
            foreach (var value in values(row))
            {
                if (!found.TryGetValue(value, out var at)) found[value] = at = [];
                at.Add(row.No);
            }
        return found;
    }

    /// <summary>The column behind a field path of the tag rules: <c>stones.add[0].weightUnit</c> → <c>stone1_unit</c>.</summary>
    private static string Column(string field, ImportRow row)
    {
        if (field.StartsWith("huids.", StringComparison.Ordinal)) return "huid";
        if (field.StartsWith("stones.add[", StringComparison.Ordinal))
        {
            var close = field.IndexOf(']');
            var group = row.Stones[int.Parse(field.AsSpan(11, close - 11), CultureInfo.InvariantCulture)].Group;
            return $"stone{group}_" + field[(close + 2)..] switch { "stoneTypeId" => "type", "weightUnit" => "unit", var same => same };
        }
        return field switch
        {
            "header.categoryId" => "category", "header.purityId" => "purity", "header.grossWt" => "gross_wt", "header.stoneWt" => "stone_wt",
            "header.netWt" => "net_wt", "header.fineWt" => "fine_wt", "header.makingType" => "making_type", "header.makingValue" => "making_value",
            "header.costAmount" => "cost", "header.remarks" => "remarks",
            _ => throw new InvalidOperationException($"No column for {field}."), // a new tag rule needs its column here
        };
    }
}
