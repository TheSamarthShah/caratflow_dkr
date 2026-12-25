using System.Globalization;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Inventory.Tags;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Inventory.Import;

/// <summary>
/// Stock from a CSV file in two steps (D25). CHECK reads everything, writes nothing and gives a fingerprint of every row as it
/// was understood. IMPORT gets the same file and that fingerprint, does the WHOLE check again inside its transaction and
/// refuses unless the fingerprint is the same, so it writes exactly what was shown. All rows or none.
/// </summary>
[Scoped]
public sealed class StockImportService(
    StockImportRepository repository, TransactionRunner transactions, IClientContext context, IUserAccessService access, MessageService messages, TimeProvider clock)
{
    /// <summary>More are counted but not listed: a wrong column in 10,000 rows needs no 10,000th example.</summary>
    public const int MaxProblems = 10_000;
    private const int MaxJumps = 20;

    /// <summary>The rows, what the rules made of them, and the counters before any of them moved.</summary>
    private sealed record Plan(StockImportFile File, List<PlannedPiece> Pieces, List<RawProblem> Problems, ImportRefs Refs, IReadOnlyDictionary<string, long> LastNumbers);

    public async Task<StockImportSetup> SetupAsync(CancellationToken ct) => await repository.SetupAsync(await WithCostAsync(ct), ct);

    public async Task<StockImportCheck> CheckAsync(byte[] bytes, string lang, CancellationToken ct)
    {
        var today = clock.TodayIst();
        var withCost = await WithCostAsync(ct);
        var file = StockImportFile.Read(bytes, today, withCost);
        if (!file.Readable) return await AnswerAsync(new Plan(file, [], [], NoRefs, NoNumbers), [], lang, ct);

        return await transactions.ExecuteAsync(async (scope, token) =>
        {
            // PostgreSQL itself now refuses any write of this transaction: a check can't change stock, whatever the code does.
            await scope.Connection.ExecuteAsync(new CommandDefinition("SET TRANSACTION READ ONLY", transaction: scope.Transaction, cancellationToken: token));
            var stops = new List<RawProblem>();
            if (file.Problems.Count == 0 && await StockImportRepository.EarlierAsync(null, file.ContentHash(), scope, token) is { } earlier)
            {
                // Alone: every number in the file is "already used" now, and that would only hide the reason.
                stops.Add(new(null, null, null, AlreadyCode(earlier), AlreadyParams(earlier)));
                return await AnswerAsync(new Plan(file, [], [], NoRefs, NoNumbers), stops, lang, token);
            }
            if (await repository.OpenCountAsync(scope, token) is { } count) stops.Add(new(null, null, null, MessageCodes.StockImportCountOpen, CountParams(count)));
            var plan = await PlanAsync(file, today, withCost, scope, forImport: false, token);
            return await AnswerAsync(plan, stops, lang, token, scope);
        }, ct);
    }

    /// <summary>Safe to send again: the same key answers what was stored (a lost answer, a double click).</summary>
    public async Task<StockImportResult> ImportAsync(byte[] bytes, Guid key, string? fingerprint, string? fileName, CancellationToken ct)
    {
        if (key == Guid.Empty) AppErrors.Validation(MessageCodes.ValidationError, field: "key");
        var today = clock.TodayIst();
        var withCost = await WithCostAsync(ct);
        var file = StockImportFile.Read(bytes, today, withCost);
        if (!file.Readable || file.Problems.Count > 0) AppErrors.Conflict(MessageCodes.StockImportCheckAgain);
        var contentHash = file.ContentHash();

        try
        {
            return await transactions.ExecuteAsync(async (scope, token) =>
            {
                await StockImportRepository.LockImportsAsync(scope, token);
                // After the lock: a first try that is still running has ended by now, and its result is found here.
                if (await StockImportRepository.EarlierAsync(key, contentHash, scope, token) is { } earlier)
                {
                    if (earlier.ImportKey == key && earlier.SameRows && earlier.BranchId == context.BranchId)
                        return new StockImportResult(earlier.Id, earlier.Pieces, await StockImportRepository.TotalsAsync(earlier.Id, scope, token), true);
                    if (!earlier.SameRows) AppErrors.Conflict(MessageCodes.StockImportCheckAgain); // the key belongs to another file
                    AppErrors.Conflict(AlreadyCode(earlier), AlreadyParams(earlier));
                }
                // A count that starts after this moment is no problem: its start list is one snapshot, and our ENTRY movements
                // are not in it, so the pieces are "added during the count" (D20).
                if (await repository.OpenCountAsync(scope, token) is { } count) AppErrors.Conflict(MessageCodes.StockImportCountOpen, CountParams(count));

                var plan = await PlanAsync(file, today, withCost, scope, forImport: true, token);
                if (plan.Problems.Count > 0 || StockImportRules.Fingerprint(plan.Pieces) != fingerprint) AppErrors.Conflict(MessageCodes.StockImportCheckAgain);

                await GiveNumbersAsync(plan, scope, token);
                var id = await repository.InsertAsync(key, FileName(fileName), contentHash, plan.Pieces, scope, token);
                return new StockImportResult(id, plan.Pieces.Count, await StockImportRepository.TotalsAsync(id, scope, token), false);
            }, ct);
        }
        // A counter saved a tag with the same HUID between our check and our insert. Nothing is stored; the next check names it.
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            AppErrors.Conflict(MessageCodes.StockImportCheckAgain, inner: pg);
            throw; // unreachable
        }
    }

    public async Task<PagedResult<StockImportPiece>> PiecesAsync(long id, StockImportListRequest request, CancellationToken ct)
    {
        var page = await repository.PiecesAsync(id, request, ct);
        if (page is null) AppErrors.NotFound(MessageCodes.StockImportNotFound);
        return page;
    }

    // ---- check and import share all of this ----------------------------------------------------------------------------

    private async Task<Plan> PlanAsync(StockImportFile file, DateOnly today, bool withCost, ClientWriteScope scope, bool forImport, CancellationToken ct)
    {
        var (categories, purities, stoneTypes) = await StockImportRepository.MastersAsync(scope, lockRows: forImport, ct);
        var suppliers = await repository.SuppliersAsync(file.Rows.Where(r => r.Supplier is not null).Select(r => r.Supplier!.ToUpperInvariant()).Distinct().ToArray(), scope, ct);

        // The counters BEFORE the numbers: in the import this waits for a counter that is saving a tag with one of these
        // prefixes, so its number is among the used ones below. In a fixed order, so two transactions can't deadlock.
        var highest = Highest(file.Rows);
        var prefixes = highest.Keys.Order(StringComparer.Ordinal).ToArray();
        var last = await StockImportRepository.CountersAsync(prefixes, scope, ct);
        if (forImport)
            foreach (var prefix in prefixes) await StockImportRepository.TakeNumbersAsync(prefix, highest[prefix], 0, scope, ct);

        var tagNos = file.Rows.Where(r => r.TagNo is not null).Select(r => r.TagNo!).Distinct().ToArray();
        var huids = file.Rows.SelectMany(r => r.Huids).Distinct().ToArray();
        var refs = new ImportRefs
        {
            Categories = categories,
            Purities = purities.DistinctBy(p => p.Code.ToUpperInvariant()).ToDictionary(p => p.Code.ToUpperInvariant(), StringComparer.Ordinal),
            StoneTypes = stoneTypes.DistinctBy(s => s.Code.ToUpperInvariant()).ToDictionary(s => s.Code.ToUpperInvariant(), StringComparer.Ordinal),
            Suppliers = suppliers,
            UsedTagNos = await StockImportRepository.UsedTagNosAsync(tagNos, scope, ct),
            HuidsInStock = huids.Length == 0 ? new Dictionary<string, string>() : await TagHuidRepository.InStockElsewhereAsync(huids, null, scope, ct),
        };
        var (pieces, problems) = StockImportRules.Apply(file, refs, withCost, today, context.BranchId);
        return new Plan(file, pieces, problems, refs, last);
    }

    /// <summary>Our own numbers for the rows without one, in the order of the file.</summary>
    private static async Task GiveNumbersAsync(Plan plan, ClientWriteScope scope, CancellationToken ct)
    {
        foreach (var group in plan.Pieces.Where(p => p.Tag.TagNo.Length == 0).GroupBy(p => p.TagPrefix).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var rows = group.ToList();
            var next = await StockImportRepository.TakeNumbersAsync(group.Key, 0, rows.Count, scope, ct) - rows.Count;
            foreach (var piece in rows) piece.Tag.TagNo = TagRepository.FormatTagNo(group.Key, ++next);
        }
    }

    /// <summary>The highest old number per prefix, of those our own counter could make.</summary>
    private static Dictionary<string, long> Highest(IEnumerable<ImportRow> rows)
    {
        var highest = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row.TagNo is not null && TagNumbers.OwnShape(row.TagNo) is { } own && own.No > highest.GetValueOrDefault(own.Prefix)) highest[own.Prefix] = own.No;
        return highest;
    }

    // ---- the check's answer ----------------------------------------------------------------------------------------------

    private async Task<StockImportCheck> AnswerAsync(Plan plan, List<RawProblem> stops, string lang, CancellationToken ct, ClientWriteScope? scope = null)
    {
        // OrderBy is stable: within a row the problems keep the order of its columns' checks. File problems (row 0) first.
        var all = stops.Concat(plan.File.Problems.Concat(plan.Problems).OrderBy(p => p.Row ?? 0)).ToList();
        var problems = new List<StockImportProblem>();
        foreach (var p in all.Take(MaxProblems)) problems.Add(new(p.Row, p.Column, p.Value, p.Code, await TextAsync(p.Code, p.Params)));

        var warnings = new List<StockImportWarning>();
        async Task Warn(string code, object parameters, bool important = false) => warnings.Add(new(code, await TextAsync(code, parameters), important));
        var jumps = Jumps(plan);
        foreach (var j in jumps.Take(MaxJumps)) await Warn(ImportCodes.WarnJump, new { row = j.Row, tagNo = j.TagNo, prefix = j.Prefix, last = j.From, next = TagRepository.FormatTagNo(j.Prefix, j.To + 1) }, true);
        if (jumps.Count > MaxJumps) await Warn(ImportCodes.WarnMoreJumps, new { n = jumps.Count - MaxJumps }, true);

        if (plan.File.ZerosMayBeLost() is { } zeros) await Warn(ImportCodes.WarnZerosLost, new { n = zeros.Count, tagNo = zeros.Example });

        var pieces = plan.Pieces;
        async Task Count(string code, int n) { if (n > 0) await Warn(code, new { n }); }
        if (scope is not null)
        {
            var nameless = pieces.Where(p => p.Tag.TagNo.Length == 0 && p.Huids.Count == 0).ToList();
            if (nameless.Count > 0)
            {
                var known = await repository.LookalikesAsync(nameless.Select(p => p.Tag.CategoryId).Distinct().ToArray(), scope, ct);
                await Count(ImportCodes.WarnLookalike, nameless.Count(p => known.Contains(new Lookalike(p.Tag.CategoryId, p.Tag.PurityId, p.Tag.GrossWt, p.Tag.StoneWt))));
            }
        }
        await Count(ImportCodes.WarnNoHuid, pieces.Count(p => p.Huids.Count == 0));
        await Count(ImportCodes.WarnNoPrice, pieces.Sum(p => p.Stones.Count(s => s.Rate is null && s.Amount == 0)));
        await Count(ImportCodes.WarnMakingDefault, pieces.Count(p => p.MakingFromCategory));
        await Count(ImportCodes.WarnNoDate, pieces.Count(p => p.NoDate));

        var dates = plan.File.Rows.Where(r => r.ReceivedOn is not null).Select(r => r.ReceivedOn!.Value).ToList();
        return new StockImportCheck(
            plan.File.Rows.Count, plan.File.EmptyRows, plan.File.Rows.Count - pieces.Count, all.Count, problems, warnings,
            pieces.GroupBy(p => (p.MetalType, p.PurityCode)).OrderBy(g => g.Key.MetalType, StringComparer.Ordinal).ThenBy(g => g.Key.PurityCode, StringComparer.Ordinal)
                .Select(g => new StockImportTotal(g.Key.PurityCode, g.Key.MetalType, g.Count(), g.Sum(p => p.Tag.GrossWt), g.Sum(p => p.Tag.NetWt), g.Sum(p => p.Tag.FineWt))).ToList(),
            Highest(plan.File.Rows).Where(h => h.Value > plan.LastNumbers.GetValueOrDefault(h.Key)).OrderBy(h => h.Key, StringComparer.Ordinal)
                .Select(h => new StockImportNumber(h.Key, TagRepository.FormatTagNo(h.Key, h.Value + 1))).ToList(),
            dates.Count == 0 ? null : dates.Min(), dates.Count == 0 ? null : dates.Max(),
            all.Count == 0 && pieces.Count > 0 ? StockImportRules.Fingerprint(pieces) : null);

        async Task<string> TextAsync(string code, object? parameters) =>
            (await messages.GetAsync(code, lang, parameters: AppErrors.Detail(code, null, parameters).Parameters, ct: ct)).Text;
    }

    private sealed record Jump(int Row, string TagNo, string Prefix, long From, long To);

    /// <summary>
    /// The old numbers that, on their own, move a counter by more than <see cref="TagNumbers.JumpWarning"/>. Walked upwards from
    /// where the counter stands: RG00001 to RG05000 are no jump, an RG90001 among them is, and it is the one named.
    /// </summary>
    private static List<Jump> Jumps(Plan plan)
    {
        var last = new Dictionary<string, long>(plan.LastNumbers, StringComparer.Ordinal);
        var jumps = new List<Jump>();
        foreach (var (row, own) in plan.File.Rows.Select(r => (Row: r, Own: r.TagNo is null ? null : TagNumbers.OwnShape(r.TagNo)))
                     .Where(x => x.Own is not null).Select(x => (x.Row, x.Own!.Value)).OrderBy(x => x.Value.No))
        {
            var from = last.GetValueOrDefault(own.Prefix);
            if (own.No - from > TagNumbers.JumpWarning) jumps.Add(new(row.No, row.TagNo!, own.Prefix, from, own.No));
            if (own.No > from) last[own.Prefix] = own.No;
        }
        return jumps;
    }

    private static readonly IReadOnlyDictionary<string, long> NoNumbers = new Dictionary<string, long>();
    private static readonly ImportRefs NoRefs = new()
    {
        Categories = [], Purities = new Dictionary<string, PurityRef>(), StoneTypes = new Dictionary<string, StoneTypeRef>(),
        Suppliers = new Dictionary<string, long>(), UsedTagNos = new HashSet<string>(), HuidsInStock = new Dictionary<string, string>(),
    };

    private string AlreadyCode(EarlierImport e) => e.BranchId == context.BranchId ? MessageCodes.StockImportAlready : MessageCodes.StockImportAlreadyElsewhere;
    private object? AlreadyParams(EarlierImport e) =>
        e.BranchId == context.BranchId ? new { no = e.Id, at = Ist(e.CreatedAt), by = e.CreatedBy, pieces = e.Pieces } : null;
    private static object CountParams(OpenCountRow c) => new { no = c.Id, at = Ist(c.StartedAt), by = c.StartedBy };
    private static string Ist(DateTimeOffset at) => at.ToIst().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Only a label on the page. Control characters out, cut to the column.</summary>
    private static string FileName(string? name)
    {
        var clean = new string((name ?? "").Where(c => !char.IsControl(c) && !char.IsSurrogate(c)).ToArray()).Trim();
        return clean.Length == 0 ? "stock.csv" : clean.Length > 200 ? clean[..200] : clean;
    }

    private async Task<bool> WithCostAsync(CancellationToken ct) => (await access.GetAsync(ct)).Has(Permissions.StockViewCost);
}
