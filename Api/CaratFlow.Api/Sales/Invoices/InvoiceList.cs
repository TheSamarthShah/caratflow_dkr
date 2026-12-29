using System.Data;
using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Cash;
using CaratFlow.Api.Ledger;
using CaratFlow.Api.Sales.Billing;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Sales.Invoices;

// ---- Request and response -------------------------------------------------------------------------------------

/// <summary>
/// The posted bills list's filters, plus the grid's sort and page. Blank dates mean today (IST), except with a customer
/// or phone and BOTH dates blank: then the last 366 days (a customer back with last month's bill). A bill number, tag
/// or HUID finds a bill whatever its date: the dates are then ignored.
/// </summary>
/// <param name="Number">Digits only (at most 6): the end of the number, so 123 finds MAIN/2627/000123. Otherwise the whole number.</param>
/// <param name="Phone">The whole number, in any spelling (98765 43210, +919876543210, …).</param>
/// <param name="Status">POSTED or VOID; blank = both. With VOID the dates are the days of the VOID (IST), not the bill's
/// date: a void of last month's bill shows today, so a void can't hide behind an old bill date.</param>
public sealed record InvoiceListRequest(
    DateOnly? From, DateOnly? To, string? Number, string? Customer, string? Phone, string? Status, string? TagNo, string? Huid,
    IReadOnlyList<GridSort>? Sort, GridPage? Page);

/// <param name="VoidedAt">A VOID bill's void: when, by whom, why. Null on a POSTED bill.</param>
/// <param name="CopiesBeforeVoid">How many prints were opened before the void (0 or more on a VOID bill, else null): a
/// void after a printed original means a customer may have walked out with the piece and a valid-looking bill.</param>
/// <param name="VoidedByPoster">The same person posted and voided the bill (false when the poster is unknown, before 113).</param>
public sealed record InvoiceListItem(
    long Id, string InvoiceNo, DateOnly InvoiceDate, string? CustName, string? CustPhone, int Items, decimal NetPayable,
    string? PaymentModes, string Status, string? PostedBy,
    DateTimeOffset? VoidedAt = null, string? VoidedBy = null, string? VoidReason = null, int? CopiesBeforeVoid = null,
    bool VoidedByPoster = false)
{
    /// <summary>Still to pay of a rest that went on udhaar (D24); null: the bill had none, is void, or the user may not see accounts.</summary>
    public decimal? Due { get; init; } // not in the constructor: Dapper matches its parameters with the columns one to one
}

/// <summary>An amount per payment mode.</summary>
public sealed record ModeTotal(string Mode, decimal Amount);

/// <summary>Receipts of one payment mode: money in, money out, how many (D24).</summary>
public sealed record ReceiptTotal(string Mode, decimal In, decimal Out, int Count);

/// <summary>One mode of <see cref="DrawerSums.SupplierPayments"/>: paid, and taken back (D27).</summary>
public sealed record SupplierTotal(string Mode, decimal Out, decimal In, int Count);

/// <summary>
/// The cash-drawer strip, over the WHOLE filter (not the page) and whatever the status filter says:
/// <list type="bullet">
/// <item><c>Bills</c>, <c>NetPayable</c>: POSTED bills dated in the range (sales; a void bill is no sale);</item>
/// <item><c>Voided</c>: bills VOIDED on those days, whatever their own date (agrees with <c>Refunded</c> and the VOID filter);</item>
/// <item><c>Received</c>: payments of bills dated in the range, POSTED or VOID: a bill voided later was still paid that day;</item>
/// <item><c>Refunded</c>: refunds made on those days (refunded_on), whatever the bill's date;</item>
/// <item><c>OnUdhaar</c>: what the POSTED bills dated in the range put on customers' accounts (D24);</item>
/// <item><c>Receipts</c>: money from and to customers' accounts on those days. Null with a bill number, tag or HUID: a
/// receipt has none, so the strip is about bills only then. There is no total over the modes: total minus UPI and card
/// would be the hidden cash;</item>
/// <item><c>Drawer</c>: received minus refunded, plus receipts in minus out, per mode. Voiding yesterday's bill today leaves yesterday's strip as it was.</item>
/// <item><c>CashHidden</c>: the CASH rows are left out of all these lists (D21), because the user may not see the day
/// close's figures (no <c>cash.view</c>) and the dates touch a day that is not closed yet: the strip would give the
/// counter the expected amount before the count. <c>NetPayable</c> is then null too: net payable minus the other modes
/// IS the cash.</item>
/// </list>
/// </summary>
public sealed record InvoiceListSums(
    int Bills, decimal? NetPayable, IReadOnlyList<ModeTotal> Received, int Voided = 0,
    IReadOnlyList<ModeTotal>? Refunded = null, IReadOnlyList<ModeTotal>? Drawer = null, bool CashHidden = false,
    decimal OnUdhaar = 0m, IReadOnlyList<ReceiptTotal>? Receipts = null);

/// <param name="From">The dates the server used (null when a number, tag or HUID made it search all dates): the screen
/// shows the server's day, not the counter PC's clock.</param>
public sealed record InvoiceListResponse(
    IReadOnlyList<InvoiceListItem> Rows, InvoiceListSums Sums, DateOnly? From, DateOnly? To, bool AllDates);

// ---- Query ------------------------------------------------------------------------------------------------------

/// <summary>
/// POSTED and VOID bills of the signed-in branch (D2), newest first, with the cash-drawer sums. The count, the page and
/// the sums run in ONE read-only REPEATABLE READ transaction, so a bill posted meanwhile is in all of them or in none.
/// </summary>
[Scoped]
public sealed partial class InvoiceList(IClientDb db, IClientContext context, TimeProvider clock, IUserAccessService access)
{
    private const int MaxDays = 366;

    private static readonly GridQueryMap Map = new(new Dictionary<string, GridColumn>
    {
        ["invoiceNo"] = new("i.invoice_no", GridColumnType.Text, Filterable: false),
        ["invoiceDate"] = new("i.invoice_date", GridColumnType.Date, Filterable: false),
        ["custName"] = new("i.cust_name", GridColumnType.Text, Filterable: false),
        ["netPayable"] = new("i.net_payable", GridColumnType.Number, Filterable: false),
        ["status"] = new("i.status", GridColumnType.Text, Filterable: false),
    }, defaultOrder: "i.invoice_date DESC, i.id DESC", tieBreaker: "i.id DESC");

    public async Task<(InvoiceListResponse Response, PaginationMeta Meta)> QueryAsync(InvoiceListRequest request, CancellationToken ct)
    {
        var p = new DynamicParameters();
        p.Add("cf_branch", context.BranchId);
        var f = Filters(request, p);
        var grid = GridQuerySql.Build(new GridQueryRequest(request.Sort, null, null, request.Page), Map, p);

        // The bill's own date, the day of its void, the day of a refund: three ranges over the same days (all TRUE when a
        // number, tag or HUID searches every date). The void range compares instants, so its index can be used.
        var billDays = f.From is null ? "TRUE" : "i.invoice_date BETWEEN @f_from AND @f_to";
        var voidDays = f.From is null ? "i.status = 'VOID'" : "i.status = 'VOID' AND i.voided_at >= @f_void_from AND i.voided_at < @f_void_to";
        var receiptDays = f.From is null ? "FALSE" : "rc.receipt_date BETWEEN @f_from AND @f_to";
        var refundDays = f.From is null ? "TRUE" : "r.refunded_on BETWEEN @f_from AND @f_to";
        if (f.From is { } from && f.To is { } to)
        {
            p.Add("f_void_from", from.StartOfIstDay());
            p.Add("f_void_to", to.AddDays(1).StartOfIstDay());
        }
        // The rows: the status filter, and with VOID the days of the void (a void of last month's bill shows today).
        var rows = f.Status switch
        {
            DocumentStatus.Void => $"{f.Where} AND {voidDays}",
            DocumentStatus.Posted => $"{f.Where} AND i.status = 'POSTED' AND {billDays}",
            _ => $"{f.Where} AND {billDays}",
        };

        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await conn.ExecuteAsync(new CommandDefinition("SET TRANSACTION READ ONLY", transaction: tx, cancellationToken: ct));

        var page = await conn.QueryPageAsync<InvoiceListItem>("""
            i.id AS "Id", i.invoice_no AS "InvoiceNo", i.invoice_date AS "InvoiceDate", i.cust_name AS "CustName",
            i.cust_phone AS "CustPhone",
            (SELECT count(*)::int FROM sales.invoice_line l WHERE l.invoice_id = i.id) AS "Items",
            i.net_payable AS "NetPayable",
            (SELECT string_agg(DISTINCT pm.mode, ', ' ORDER BY pm.mode) FROM sales.invoice_payment pm WHERE pm.invoice_id = i.id) AS "PaymentModes",
            i.status AS "Status",
            -- Bills posted before migration 113 have no posted_by. Nothing but a void writes a posted row, so a POSTED row's
            -- last writer is its poster; a VOID row's is the voider, who is never shown as the poster.
            COALESCE(i.posted_by, CASE WHEN i.status = 'POSTED' THEN i.updated_by END) AS "PostedBy",
            i.voided_at AS "VoidedAt", i.voided_by AS "VoidedBy", i.void_reason AS "VoidReason",
            -- Prints opened before the void. A print that queued behind the void's lock started its transaction earlier,
            -- so its printed_at may still be before voided_at: it can be counted here although it printed the VOID copy.
            CASE WHEN i.status = 'VOID'
                 THEN (SELECT count(*)::int FROM sales.invoice_print pr WHERE pr.invoice_id = i.id AND pr.printed_at < i.voided_at)
            END AS "CopiesBeforeVoid",
            COALESCE(i.status = 'VOID' AND i.voided_by = i.posted_by, FALSE) AS "VoidedByPoster"
            """, "sales.invoice i", rows, grid, ct, tx);

        // Each sum is its own query over bills, payments or refunds: joining them would repeat a bill once per payment or
        // refund line. Every filter is a condition on the bill (EXISTS for tags and HUIDs), so nothing is counted twice.
        var bills = await conn.QuerySingleAsync<(int Bills, decimal Net)>(new CommandDefinition(
            DrawerSums.Sales($"{f.Where} AND i.status = 'POSTED' AND {billDays}"), p, tx, cancellationToken: ct));
        var voided = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"""
            SELECT count(*)::int FROM sales.invoice i WHERE {f.Where} AND {voidDays}
            """, p, tx, cancellationToken: ct));
        var onUdhaar = await conn.ExecuteScalarAsync<decimal>(new CommandDefinition($"""
            SELECT COALESCE(sum(i.net_payable - i.paid_total), 0) FROM sales.invoice i WHERE {f.Where} AND i.status = 'POSTED' AND {billDays}
            """, p, tx, cancellationToken: ct));
        // The same queries as the day close's expected cash (D21): DrawerSums is their one copy.
        var received = (await conn.QueryAsync<ModeTotal>(new CommandDefinition(
            DrawerSums.Received(f.Where, billDays) + " ORDER BY 1", p, tx, cancellationToken: ct))).AsList();
        var refunded = (await conn.QueryAsync<ModeTotal>(new CommandDefinition(
            DrawerSums.Refunded(f.Where, refundDays) + " ORDER BY 1", p, tx, cancellationToken: ct))).AsList();
        var receipts = (await conn.QueryAsync<ReceiptTotal>(new CommandDefinition(
            DrawerSums.Receipts(f.ReceiptWhere, receiptDays) + " ORDER BY 1", p, tx, cancellationToken: ct))).AsList();
        var me = await access.GetAsync(ct);
        var billRows = me.Has(Permissions.UdhaarView) ? await WithDueAsync(page.Rows, conn, tx, ct) : page.Rows;
        // D21: without cash.view, no cash figure of a day that is not closed yet (all dates, with a number, tag or HUID,
        // always touch today). Decided by the server: the CASH rows are simply not in the answer.
        var hideCash = !me.Has(Permissions.CashView)
                       && (f.From is null || await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                           CashSql.TouchesOpenDay, new { cf_branch = context.BranchId, from = f.From, to = f.To }, tx, cancellationToken: ct)));
        await tx.CommitAsync(ct);

        var drawer = DrawerSums.Drawer(received, refunded, receipts);
        if (hideCash)
        {
            received.RemoveAll(m => m.Mode == PaymentModes.Cash);
            refunded.RemoveAll(m => m.Mode == PaymentModes.Cash);
            drawer.RemoveAll(m => m.Mode == PaymentModes.Cash);
            receipts.RemoveAll(m => m.Mode == PaymentModes.Cash);
        }
        // Net payable minus the other modes is the cash: it goes with the cash.
        var sums = new InvoiceListSums(bills.Bills, hideCash ? null : bills.Net, received, voided, refunded, drawer, hideCash,
            onUdhaar, f.From is null ? null : receipts);
        return (new InvoiceListResponse(billRows, sums, f.From, f.To, AllDates: f.From is null), page.Meta);
    }

    /// <summary>
    /// "Still due" of the page's bills: three queries for the whole page, never one per row. Which bill is paid is worked out in
    /// one place only, <see cref="AccountSettler"/>.
    /// </summary>
    private static async Task<IReadOnlyList<InvoiceListItem>> WithDueAsync(
        IReadOnlyList<InvoiceListItem> rows, NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        var parties = (await conn.QueryAsync<long>(new CommandDefinition("""
            SELECT DISTINCT i.party_id FROM sales.invoice i
            WHERE i.id = ANY(@Ids) AND i.status = 'POSTED' AND i.net_payable <> i.paid_total
            """, new { Ids = rows.Select(r => r.Id).ToArray() }, tx, cancellationToken: ct))).AsList();
        if (parties.Count == 0) return rows;
        var due = (await AccountRepository.ReadAsync(parties, withCash: false, conn, tx, ct)).Values
            .SelectMany(a => a.Settle().Debts).Where(d => d.Entry.InvoiceId is not null)
            .ToDictionary(d => d.Entry.InvoiceId!.Value, d => d.Due);
        return rows.Select(r => due.TryGetValue(r.Id, out var left) ? r with { Due = left } : r).ToList();
    }

    /// <summary>What the filters decided: the conditions on the bill without its dates or status, and the dates used.</summary>
    /// <param name="ReceiptWhere">The same for the receipts <c>rc</c>: branch, customer and phone.</param>
    private sealed record Filtered(string Where, string ReceiptWhere, DateOnly? From, DateOnly? To, string? Status);

    /// <summary>
    /// The tag-number filter: the bills with a line of that tag. The number is upper-cased in C# and stored in capitals
    /// (category prefix <c>^[A-Z]{1,6}$</c> plus digits), so <c>tag_no = @f_tag</c> finds the tag by its unique index.
    /// </summary>
    public const string TagFilter = """
        EXISTS (SELECT 1 FROM sales.invoice_line l JOIN inventory.tag t ON t.id = l.tag_id
                WHERE l.invoice_id = i.id AND t.tag_no = @f_tag)
        """;

    /// <summary>
    /// The conditions on the bill shared by the page and every sum, with their parameters (every value is a parameter).
    /// The dates and the status are applied by the caller, because rows, sums and refunds use them differently.
    /// </summary>
    private Filtered Filters(InvoiceListRequest r, DynamicParameters p)
    {
        var errors = new FieldErrors();
        var where = new List<string> { DrawerSums.BranchBills };
        var receipts = new List<string> { DrawerSums.BranchReceipts };

        var number = FieldErrors.Clean(r.Number)?.ToUpperInvariant();
        var tagNo = FieldErrors.Clean(r.TagNo)?.ToUpperInvariant();
        var huid = FieldErrors.Clean(r.Huid)?.ToUpperInvariant();
        var phone = PhoneNumbers.Clean(r.Phone);
        var customer = FieldErrors.Clean(r.Customer);
        var status = FieldErrors.Clean(r.Status)?.ToUpperInvariant();

        if (number is not null)
        {
            if (Digits().IsMatch(number))
            {
                // PostgreSQL's lpad CUTS a longer text (lpad('1234567', 6, '0') = '123456') and would find another bill:
                // more than 6 digits is refused, and the padding happens here.
                if (number.Length > 6) errors.Add(MessageCodes.InvoiceNumberTooLong, "number");
                p.Add("f_seq", "%/" + number.PadLeft(6, '0'));
                where.Add("i.invoice_no LIKE @f_seq");
            }
            else
            {
                p.Add("f_no", number);
                where.Add("i.invoice_no = @f_no");
            }
        }
        if (customer is not null)
        {
            p.Add("f_cust", "%" + GridQuerySql.EscapeLike(customer) + "%");
            where.Add(@"i.cust_name ILIKE @f_cust ESCAPE '\'");
            receipts.Add(@"rc.party_name ILIKE @f_cust ESCAPE '\'");
        }
        if (phone is not null)
        {
            if (!PhoneNumbers.IsValid(phone)) errors.Add(MessageCodes.PhoneInvalid, "phone");
            else
            {
                p.Add("f_phones", PhoneNumbers.Spellings(phone));
                where.Add("i.cust_phone = ANY(@f_phones)");
                receipts.Add("rc.party_phone = ANY(@f_phones)");
            }
        }
        if (status is not null)
        {
            // Applied by the caller: VOID also switches the rows to the days of the void.
            if (status is not (DocumentStatus.Posted or DocumentStatus.Void)) errors.Add(MessageCodes.ValidationError, "status");
        }
        if (tagNo is not null)
        {
            p.Add("f_tag", tagNo);
            where.Add(TagFilter);
        }
        if (huid is not null)
        {
            if (!Huid().IsMatch(huid)) errors.Add(MessageCodes.HuidInvalid, "huid");
            p.Add("f_huid", huid);
            // The HUIDs the line printed; a line posted before migration 113 has none stored, so its tag's are read.
            where.Add("""
                EXISTS (SELECT 1 FROM sales.invoice_line l
                        WHERE l.invoice_id = i.id
                          AND (@f_huid = ANY(string_to_array(l.huids, ', '))
                               OR (l.huids IS NULL AND EXISTS (SELECT 1 FROM inventory.tag_huid h WHERE h.tag_id = l.tag_id AND h.huid = @f_huid))))
                """);
        }

        // A number, tag or HUID names one bill: it is found whatever its date.
        DateOnly? from = null, to = null;
        if (number is null && tagNo is null && huid is null)
        {
            var today = clock.TodayIst();
            // Only "today" would answer "No bills match" to a customer who brings last month's bill. The longest range
            // allowed, ending today; the answer names the dates, and the screen shows them.
            var person = customer is not null || phone is not null;
            from = r.From ?? (person && r.To is null ? today.AddDays(1 - MaxDays) : today);
            to = r.To ?? today;
            if (to < from) errors.Add(MessageCodes.DateRangeInvalid, "to");
            else if (to.Value.DayNumber - from.Value.DayNumber >= MaxDays) errors.Add(MessageCodes.DateRangeTooLong, "to", new { days = MaxDays });
            p.Add("f_from", from);
            p.Add("f_to", to);
        }
        errors.ThrowIfAny();
        return new Filtered("(" + string.Join(" AND ", where) + ")", "(" + string.Join(" AND ", receipts) + ")", from, to, status);
    }

    [GeneratedRegex("^[0-9]+$")]
    private static partial Regex Digits();

    [GeneratedRegex("^[A-Z0-9]{6}$")]
    private static partial Regex Huid();
}
