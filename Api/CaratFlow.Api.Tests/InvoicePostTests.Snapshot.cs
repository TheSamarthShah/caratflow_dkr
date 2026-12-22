using System.Globalization;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>Migration 113: the seller and line-name snapshot, and who posted a bill (D18 "Seller snapshot").</summary>
public sealed partial class InvoicePostTests
{
    /// <summary>
    /// The D6 guard and the change history were attached before 113 existed. Both must cover its columns by themselves:
    /// the guard compares the whole row (to_jsonb), the history records every column that is not skipped.
    /// </summary>
    [Fact]
    public async Task The_posted_guard_and_the_history_cover_the_new_columns()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        await using var conn = Db.OpenClient(Client);
        var id = Id(draft);

        // History: a raw update of a DRAFT's new columns is recorded, value by value.
        await conn.ExecuteAsync("UPDATE sales.invoice SET seller_legal_name = 'Raw SQL Jewellers' WHERE id = @id", new { id });
        await conn.ExecuteAsync("UPDATE sales.invoice_line SET item_name = 'Raw ring' WHERE invoice_id = @id", new { id });
        Assert.Equal("Raw SQL Jewellers", await conn.ExecuteScalarAsync<string>("""
            SELECT changes -> 'seller_legal_name' ->> 'new' FROM audit.row_change
            WHERE table_name = 'sales.invoice' AND row_key = @Key ORDER BY id DESC LIMIT 1
            """, new { Key = id.ToString(CultureInfo.InvariantCulture) }));
        Assert.Equal("Raw ring", await conn.ExecuteScalarAsync<string>("""
            SELECT changes -> 'item_name' ->> 'new' FROM audit.row_change
            WHERE table_name = 'sales.invoice_line' AND changes ? 'item_name' ORDER BY id DESC LIMIT 1
            """));

        // Guard: once posted, none of the new columns can change, not even through raw SQL as the owner.
        await PostOkAsync(await GetAsync(id));
        foreach (var sql in new[]
        {
            "UPDATE sales.invoice SET seller_gstin = '24AAAAA0000A1Z5' WHERE id = @id",
            "UPDATE sales.invoice SET seller_name = 'Renamed' WHERE id = @id",
            "UPDATE sales.invoice SET posted_by = @other WHERE id = @id",
            "UPDATE sales.invoice SET posted_at = '2020-01-01' WHERE id = @id",
            "UPDATE sales.invoice_line SET purity_name = 'Other' WHERE invoice_id = @id",
            "UPDATE sales.invoice_line SET huids = 'ZZZ999' WHERE invoice_id = @id",
        })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql, new { id, other = Client.SecondUserId }));
            Assert.Equal("CFP01", ex.SqlState);
        }
    }
}
