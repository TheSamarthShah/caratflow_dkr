using System.Data;
using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using Dapper;

namespace CaratFlow.Api.Sales.Invoices;

// ---- Request and response -------------------------------------------------------------------------------------

/// <summary>
/// The posted bills list's filters, plus the grid's sort and page. Blank dates mean today (IST), except with a customer
/// or phone and BOTH dates blank: then the last 366 days (a customer back with last month's bill). A bill number, tag
/// or HUID finds a bill whatever its date: the dates are then ignored.
/// </summary>
/// <param name="Number">Digits only (at most 6): the end of the number, so 123 finds MAIN/2627/000123. Otherwise the whole number.</param>
/// <param name="Phone">The whole number, in any spelling (98765 43210, +919876543210, …).</param>
/// <param name="Status">POSTED or VOID; blank = both.</param>
public sealed record InvoiceListRequest(
    DateOnly? From, DateOnly? To, string? Number, string? Customer, string? Phone, string? Status, string? TagNo, string? Huid,
    IReadOnlyList<GridSort>? Sort, GridPage? Page);

public sealed record InvoiceListItem(
    long Id, string InvoiceNo, DateOnly InvoiceDate, string? CustName, string? CustPhone, int Items, decimal NetPayable,
    string? PaymentModes, string Status, string? PostedBy);

/// <summary>Received per payment mode on the POSTED bills of the filter.</summary>
public sealed record ModeTotal(string Mode, decimal Amount);

/// <summary>Over the WHOLE filter, not the page, and POSTED bills only: a void bill's money was handed back.</summary>
public sealed record InvoiceListSums(int Bills, decimal NetPayable, IReadOnlyList<ModeTotal> Received);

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
public sealed partial class InvoiceList(IClientDb db, IClientContext context, TimeProvider clock)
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
        var (where, from, to) = Filters(request, p);
        var grid = GridQuerySql.Build(new GridQueryRequest(request.Sort, null, null, request.Page), Map, p);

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
            -- Bills posted before migration 113 have no posted_by; void doesn't exist yet, so the last writer is the poster.
            COALESCE(i.posted_by, CASE WHEN i.status = 'POSTED' THEN i.updated_by END) AS "PostedBy"
            """, "sales.invoice i", where, grid, ct, tx);

        // Bills and payments are added up SEPARATELY: joining payments to bills would repeat net_payable once per payment.
        var bills = await conn.QuerySingleAsync<(int Bills, decimal Net)>(new CommandDefinition($"""
            SELECT count(*)::int, COALESCE(sum(i.net_payable), 0) FROM sales.invoice i WHERE ({where}) AND i.status = 'POSTED'
            """, p, tx, cancellationToken: ct));
        var received = await conn.QueryAsync<ModeTotal>(new CommandDefinition($"""
            SELECT pm.mode AS "Mode", sum(pm.amount) AS "Amount"
            FROM sales.invoice_payment pm JOIN sales.invoice i ON i.id = pm.invoice_id
            WHERE ({where}) AND i.status = 'POSTED'
            GROUP BY pm.mode ORDER BY pm.mode
            """, p, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);

        var sums = new InvoiceListSums(bills.Bills, bills.Net, received.AsList());
        return (new InvoiceListResponse(page.Rows, sums, from, to, AllDates: from is null), page.Meta);
    }

    /// <summary>The WHERE for the page and the sums alike, with its parameters. Every value is a parameter.</summary>
    private (string Where, DateOnly? From, DateOnly? To) Filters(InvoiceListRequest r, DynamicParameters p)
    {
        var errors = new FieldErrors();
        var where = new List<string> { "i.branch_id = @cf_branch", "i.status IN ('POSTED', 'VOID')" };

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
        }
        if (phone is not null)
        {
            if (!PhoneNumbers.IsValid(phone)) errors.Add(MessageCodes.PhoneInvalid, "phone");
            else
            {
                p.Add("f_phones", PhoneNumbers.Spellings(phone));
                where.Add("i.cust_phone = ANY(@f_phones)");
            }
        }
        if (status is not null)
        {
            if (status is not (DocumentStatus.Posted or DocumentStatus.Void)) errors.Add(MessageCodes.ValidationError, "status");
            p.Add("f_status", status);
            where.Add("i.status = @f_status");
        }
        if (tagNo is not null)
        {
            p.Add("f_tag", tagNo);
            where.Add("""
                EXISTS (SELECT 1 FROM sales.invoice_line l JOIN inventory.tag t ON t.id = l.tag_id
                        WHERE l.invoice_id = i.id AND upper(t.tag_no) = @f_tag)
                """);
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
            where.Add("i.invoice_date BETWEEN @f_from AND @f_to");
        }
        errors.ThrowIfAny();
        return (string.Join(" AND ", where), from, to);
    }

    [GeneratedRegex("^[0-9]+$")]
    private static partial Regex Digits();

    [GeneratedRegex("^[A-Z0-9]{6}$")]
    private static partial Regex Huid();
}
