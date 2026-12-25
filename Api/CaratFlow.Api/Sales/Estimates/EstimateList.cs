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

namespace CaratFlow.Api.Sales.Estimates;

/// <summary>
/// Estimates of the signed-in branch (D2), newest first, with their status now. Works like the posted bills list
/// (InvoiceList). The count and the page run in one REPEATABLE READ transaction, so a bill posted meanwhile is in both or
/// in neither.
/// </summary>
[Scoped]
public sealed partial class EstimateList(IClientDb db, IClientContext context, TimeProvider clock)
{
    private const int MaxDays = 366;

    private static readonly GridQueryMap Map = new(new Dictionary<string, GridColumn>
    {
        ["estimateNo"] = new("e.estimate_no", GridColumnType.Text, Filterable: false),
        ["estimateDate"] = new("e.estimate_date", GridColumnType.Date, Filterable: false),
        ["validUntil"] = new("e.valid_until", GridColumnType.Date, Filterable: false),
        ["custName"] = new("e.cust_name", GridColumnType.Text, Filterable: false),
        ["netPayable"] = new("e.net_payable", GridColumnType.Number, Filterable: false),
    }, defaultOrder: "e.estimate_date DESC, e.id DESC", tieBreaker: "e.id DESC");

    public async Task<(EstimateListResponse Response, PaginationMeta Meta)> QueryAsync(EstimateListRequest request, CancellationToken ct)
    {
        var p = new DynamicParameters();
        p.Add("cf_branch", context.BranchId);
        p.Add("cf_today", clock.TodayIst());
        var (where, from, to) = Filters(request, p);
        var grid = GridQuerySql.Build(new GridQueryRequest(request.Sort, null, null, request.Page), Map, p);

        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await conn.ExecuteAsync(new CommandDefinition("SET TRANSACTION READ ONLY", transaction: tx, cancellationToken: ct));
        var page = await conn.QueryPageAsync<EstimateListItem>($"""
            e.id AS "Id", e.estimate_no AS "EstimateNo", e.estimate_date AS "EstimateDate", e.valid_until AS "ValidUntil",
            e.cust_name AS "CustName", e.cust_phone AS "CustPhone", e.net_payable AS "NetPayable",
            {EstimateStatus.Sql} AS "Status", pc.pieces AS "Pieces", pc.billed AS "PiecesBilled",
            (SELECT string_agg(i.invoice_no, ', ' ORDER BY i.id) FROM sales.invoice i
             WHERE i.status = 'POSTED' AND (i.estimate_id = e.id OR i.id = e.source_invoice_id)) AS "BillNos",
            pc.removed_tags AS "RemovedTags", e.created_by AS "CreatedBy"
            """, EstimateStatus.From, where, grid, ct, tx);
        await tx.CommitAsync(ct);
        return (new EstimateListResponse(page.Rows, from, to, AllDates: from is null), page.Meta);
    }

    /// <summary>The conditions with their parameters (every value is a parameter), and the dates used.</summary>
    private (string Where, DateOnly? From, DateOnly? To) Filters(EstimateListRequest r, DynamicParameters p)
    {
        var errors = new FieldErrors();
        var where = new List<string> { "e.branch_id = @cf_branch" };

        var number = FieldErrors.Clean(r.Number)?.ToUpperInvariant();
        var tagNo = FieldErrors.Clean(r.TagNo)?.ToUpperInvariant();
        var phone = PhoneNumbers.Clean(r.Phone);
        var customer = FieldErrors.Clean(r.Customer);
        var status = FieldErrors.Clean(r.Status)?.ToUpperInvariant();

        if (number is not null)
        {
            if (Digits().IsMatch(number))
            {
                if (number.Length > 6) errors.Add(MessageCodes.EstimateNumberTooLong, "number");
                p.Add("f_seq", "%/" + number.PadLeft(6, '0'));
                where.Add("e.estimate_no LIKE @f_seq");
            }
            else
            {
                p.Add("f_no", number);
                where.Add("e.estimate_no = @f_no");
            }
        }
        if (customer is not null)
        {
            p.Add("f_cust", "%" + GridQuerySql.EscapeLike(customer) + "%");
            where.Add(@"e.cust_name ILIKE @f_cust ESCAPE '\'");
        }
        if (phone is not null)
        {
            if (!PhoneNumbers.IsValid(phone)) errors.Add(MessageCodes.PhoneInvalid, "phone");
            else
            {
                p.Add("f_phones", PhoneNumbers.Spellings(phone));
                where.Add("e.cust_phone = ANY(@f_phones)");
            }
        }
        if (tagNo is not null)
        {
            p.Add("f_tag", tagNo);
            where.Add("EXISTS (SELECT 1 FROM sales.estimate_line fl WHERE fl.estimate_id = e.id AND upper(fl.tag_no) = @f_tag)");
        }
        if (status is not null)
        {
            if (!EstimateStatus.All.Contains(status)) errors.Add(MessageCodes.ValidationError, "status");
            p.Add("f_status", status);
            where.Add($"({EstimateStatus.Sql}) = @f_status");
        }
        if (r.NeverBilled is true) where.Add(EstimateStatus.NeverBilled);

        // A number or tag finds an estimate whatever its date; a person or "never billed" looks a year back by default.
        DateOnly? from = null, to = null;
        if (number is null && tagNo is null)
        {
            var today = clock.TodayIst();
            var longSearch = customer is not null || phone is not null || r.NeverBilled is true;
            from = r.From ?? (longSearch && r.To is null ? today.AddDays(1 - MaxDays) : today);
            to = r.To ?? today;
            if (to < from) errors.Add(MessageCodes.DateRangeInvalid, "to");
            else if (to.Value.DayNumber - from.Value.DayNumber >= MaxDays) errors.Add(MessageCodes.DateRangeTooLong, "to", new { days = MaxDays });
            p.Add("f_from", from);
            p.Add("f_to", to);
            where.Add("e.estimate_date BETWEEN @f_from AND @f_to");
        }
        errors.ThrowIfAny();
        return (string.Join(" AND ", where), from, to);
    }

    [GeneratedRegex("^[0-9]+$")]
    private static partial Regex Digits();
}
