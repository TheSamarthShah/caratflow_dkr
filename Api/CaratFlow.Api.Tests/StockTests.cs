using System.Net;
using System.Text.Json;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Stock (migration 110) end to end: tag numbers under parallel saves, the billing claim under parallel claims,
/// server-side weights and where they round, HUIDs, cost hidden from a cashier, the tag and its movement stored
/// or rolled back together, and the database guards. Each test instance gets its own category (and so its own
/// tag-number prefix), purity and stone type, so tests never see each other's numbers.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class StockTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly HttpClient _http = db.App.CreateClient();
    private readonly DbConnectionFactory _factory = new(db.ClientTemplate);
    private TestClient Client => db.ClientA;
    private string _owner = "", _cashier = "", _auditor = "";
    private long _category, _purity, _silverPurity, _diamond, _pearl;
    private string _prefix = "";

    public async Task InitializeAsync()
    {
        _owner = (await _http.LoginAsAsync(Client, RoleLogins.Owner)).AccessToken;
        _cashier = (await _http.LoginAsAsync(Client, RoleLogins.Cashier)).AccessToken;
        _auditor = (await _http.LoginAsAsync(Client, RoleLogins.Auditor)).AccessToken;

        // A random 6-letter prefix: its own number series per test.
        _prefix = new string(Enumerable.Range(0, 6).Select(_ => (char)('A' + Random.Shared.Next(26))).ToArray());
        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await using var conn = db.OpenClient(Client);
        _category = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO inventory.item_category (code, name, metal_type, tag_prefix) VALUES (@C, 'Test ring', 'GOLD', @P) RETURNING id
            """, new { C = $"TC{suffix}", P = _prefix });
        _purity = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.metal_purities (code, name, metal_type, touch_percent) VALUES (@C, 'Test 22K', 'GOLD', 91.6) RETURNING id
            """, new { C = $"TG{suffix}" });
        _silverPurity = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.metal_purities (code, name, metal_type, touch_percent) VALUES (@C, 'Test silver', 'SILVER', 92.5) RETURNING id
            """, new { C = $"TS{suffix}" });
        _diamond = await conn.ExecuteScalarAsync<long>(
            "INSERT INTO inventory.stone_type (code, name, default_unit) VALUES (@C, 'Test diamond', 'CT') RETURNING id", new { C = $"TD{suffix}" });
        _pearl = await conn.ExecuteScalarAsync<long>(
            "INSERT INTO inventory.stone_type (code, name, default_unit) VALUES (@C, 'Test pearl', 'G') RETURNING id", new { C = $"TP{suffix}" });
    }

    /// <summary>Closes this instance's connection pool: one per test, or the server runs out of connections.</summary>
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    // ---- helpers ------------------------------------------------------------------------------------------

    private object Header(decimal gross, long? id = null, int? rowVersion = null, long? purity = null, decimal? cost = null,
        decimal? stoneWt = null, decimal? netWt = null, decimal? fineWt = null, Guid? saveKey = null) => new
    {
        id, rowVersion, categoryId = _category, purityId = purity ?? _purity, grossWt = gross,
        stoneWt, netWt, fineWt, makingType = "PER_GRAM", makingValue = 450.5m, costAmount = cost, saveKey,
    };

    private static object Lines(params object[] add) => new { add, update = Array.Empty<object>(), delete = Array.Empty<object>() };

    private Task<HttpResponseMessage> Save(object header, object? stones = null, object? huids = null, string? token = null) =>
        _http.SendJsonAsync("/api/stock/tags/save", new { header, stones, huids }, token ?? _owner);

    private async Task<TagSaveResponse> SaveOk(object header, object? stones = null, object? huids = null, string? token = null)
    {
        var response = await Save(header, stones, huids, token);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.ReadAsync<TagSaveResponse>()).Data!;
    }

    private static async Task<List<(string Code, string? Field)>> Errors(HttpResponseMessage response) =>
        (await response.ReadAsync<object>()).Messages.Select(m => (m.Code, m.Field)).ToList();

    private static string Huid() => Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private TagStockService StockService(ClientDb clientDb) =>
        new(new TransactionRunner(clientDb), new FakeClientContext(Client, "owner", Client.HomeBranchId));

    private ClientDb ClientDb() => new(new FakeClientContext(Client, "owner", Client.HomeBranchId), _factory);

    // ---- tag numbers --------------------------------------------------------------------------------------

    // ---- a new tag's save is safe to repeat (save key, migration 121) ---------------------------------------

    private async Task<(int Tags, int Entries)> CountByKeyAsync(Guid key)
    {
        await using var conn = db.OpenClient(Client);
        return await conn.QuerySingleAsync<(int, int)>("""
            SELECT (SELECT count(*)::int FROM inventory.tag WHERE save_key = @Key),
                   (SELECT count(*)::int FROM inventory.stock_movement m JOIN inventory.tag t ON t.id = m.tag_id
                    WHERE t.save_key = @Key AND m.movement_type = 'ENTRY')
            """, new { Key = key });
    }

    [Fact]
    public async Task The_same_new_tag_saved_twice_is_one_piece_with_the_same_answer()
    {
        var key = Guid.NewGuid();
        var first = await SaveOk(Header(10.5m, saveKey: key));
        var again = await SaveOk(Header(10.5m, saveKey: key)); // the first answer was lost

        Assert.Equal(first.Tag.Id, again.Tag.Id);
        Assert.Equal(first.Tag.TagNo, again.Tag.TagNo);
        Assert.Equal(first.Tag.RowVersion, again.Tag.RowVersion);
        Assert.Equal(first.Warnings, again.Warnings);
        Assert.Equal((1, 1), await CountByKeyAsync(key));
    }

    [Fact]
    public async Task The_same_new_tag_saved_twice_at_once_is_one_piece()
    {
        var key = Guid.NewGuid();
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SaveOk(Header(7.25m, saveKey: key))));
        Assert.Single(answers.Select(a => a.Tag.Id).Distinct());
        Assert.Equal((1, 1), await CountByKeyAsync(key));
    }

    [Fact]
    public async Task Add_another_sends_a_new_key_and_gets_a_new_piece()
    {
        var first = await SaveOk(Header(5m, saveKey: Guid.NewGuid()));
        var second = await SaveOk(Header(5m, saveKey: Guid.NewGuid()));
        Assert.NotEqual(first.Tag.Id, second.Tag.Id);
    }

    [Fact]
    public async Task A_key_whose_piece_is_now_at_another_branch_is_refused_without_showing_it()
    {
        var key = Guid.NewGuid();
        var saved = await SaveOk(Header(6m, saveKey: key));
        await using (var conn = db.OpenClient(Client))
        {
            // As if the piece had been transferred since.
            await conn.ExecuteAsync(
                "UPDATE inventory.tag SET branch_id = @Other WHERE id = @Id", new { Other = Client.OtherBranchId, saved.Tag.Id });
        }

        var response = await Save(Header(6m, saveKey: key));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal([(MessageCodes.TagSaveKeyOtherBranch, (string?)null)], await Errors(response));
    }

    [Fact]
    public async Task An_edit_keeps_the_key_of_the_save_that_made_the_tag()
    {
        var key = Guid.NewGuid();
        var saved = await SaveOk(Header(8m, saveKey: key));
        await SaveOk(Header(8.5m, id: saved.Tag.Id, rowVersion: saved.Tag.RowVersion, saveKey: Guid.NewGuid()));
        Assert.Equal((1, 1), await CountByKeyAsync(key));
    }

    [Fact]
    public async Task Parallel_saves_get_different_consecutive_tag_numbers()
    {
        // Ten counters press Save at the same moment with the same category (one prefix, one series).
        var saves = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => SaveOk(Header(1m))));

        var numbers = saves.Select(s => s.Tag.TagNo).Order().ToList();
        Assert.Equal(Enumerable.Range(1, 10).Select(n => $"{_prefix}{n:D5}"), numbers);
    }

    [Fact]
    public async Task A_rolled_back_save_leaves_no_tag_no_movement_and_no_used_number()
    {
        await SaveOk(Header(1m)); // the series now stands at 1
        await using var conn = db.OpenClient(Client);
        // A fault in the movement insert, only for this test's odd gross weight.
        var trigger = $"trg_test_fail_{_prefix.ToLowerInvariant()}";
        await conn.ExecuteAsync($"""
            CREATE OR REPLACE FUNCTION inventory.{trigger}() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN RAISE EXCEPTION 'test fault'; END $$;
            CREATE TRIGGER {trigger} BEFORE INSERT ON inventory.stock_movement
            FOR EACH ROW WHEN (NEW.gross_wt = 7.777) EXECUTE FUNCTION inventory.{trigger}();
            """);
        try
        {
            var failed = await Save(Header(7.777m), huids: Lines(new { huid = Huid() }));
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }
        finally
        {
            await conn.ExecuteAsync($"DROP TRIGGER {trigger} ON inventory.stock_movement; DROP FUNCTION inventory.{trigger}();");
        }

        Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT count(*) FROM inventory.tag WHERE category_id = @C AND gross_wt = 7.777", new { C = _category }));
        Assert.Equal(1L, await conn.ExecuteScalarAsync<long>("SELECT last_no FROM inventory.tag_number_series WHERE prefix = @P", new { P = _prefix }));
        // The next save takes number 2: the rollback undid the increment too.
        Assert.Equal($"{_prefix}00002", (await SaveOk(Header(7.777m))).Tag.TagNo);
    }

    // ---- weights ------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_server_computes_stone_net_and_fine_weight_rounding_each_stone_line()
    {
        var saved = await SaveOk(
            Header(5.000m),
            Lines(
                new { stoneTypeId = _diamond, pieces = 12, weight = 0.013m, weightUnit = "CT", rate = 45000m },   // 0.0026 → 0.003 g
                new { stoneTypeId = _diamond, pieces = 3, weight = 0.012m, weightUnit = "CT" },                   // 0.0024 → 0.002 g
                new { stoneTypeId = _pearl, pieces = 1, weight = 0.250m, weightUnit = "G", amount = 300m }),      // grams as they are
            Lines(new { huid = Huid() }));

        var tag = saved.Tag;
        Assert.Equal([0.003m, 0.002m, 0.250m], tag.Stones.Select(s => s.WeightG));
        Assert.Equal(585.00m, tag.Stones[0].Amount);   // 0.013 × 45000
        Assert.Equal(0.255m, tag.StoneWt);              // sum of the rounded lines
        Assert.Equal(4.745m, tag.NetWt);                // 5.000 − 0.255, exact
        Assert.Equal(4.346m, tag.FineWt);               // 4.745 × 0.916 = 4.34642
        Assert.Equal(91.6m, tag.TouchPercent);          // the purity's touch, kept on the tag
        Assert.Empty(saved.Warnings);
    }

    [Fact]
    public async Task Fine_weight_rounds_an_exact_tie_away_from_zero()
    {
        // 0.125 × 91.6 / 100 = 0.1145 exactly: half away from zero gives 0.115 (banker's rounding would give 0.114).
        var tag = (await SaveOk(Header(0.125m, fineWt: 0.115m))).Tag;
        Assert.Equal(0.115m, tag.FineWt);
    }

    [Fact]
    public async Task Client_weights_that_differ_and_typed_weights_with_4_decimals_are_refused()
    {
        var mismatch = await Save(Header(5m, stoneWt: 0m, netWt: 5m, fineWt: 4.579m)); // server: 4.580
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
        var message = (await mismatch.ReadAsync<object>()).Messages.Single();
        Assert.Equal((MessageCodes.WeightMismatch, "header.fineWt"), (message.Code, message.Field));

        var stoneMismatch = await Save(Header(5m), Lines(new { stoneTypeId = _diamond, pieces = 1, weight = 0.013m, weightUnit = "CT", weightG = 0.0026m }));
        Assert.Contains((MessageCodes.WeightMismatch, "stones.add[0].weightG"), await Errors(stoneMismatch));

        var tooPrecise = await Save(Header(5.1234m), Lines(new { stoneTypeId = _diamond, pieces = 1, weight = 0.0125m, weightUnit = "CT" }));
        Assert.Equal(
            [(MessageCodes.TooManyDecimals, "header.grossWt"), (MessageCodes.TooManyDecimals, "stones.add[0].weight")],
            await Errors(tooPrecise));

        var amount = await Save(Header(5m), Lines(new { stoneTypeId = _diamond, pieces = 1, weight = 0.5m, weightUnit = "CT", rate = 100m, amount = 49m }));
        Assert.Equal((MessageCodes.StoneAmountMismatch, (string?)"stones.add[0].amount"), Assert.Single(await Errors(amount)));
    }

    [Fact]
    public async Task Net_weight_must_be_above_zero_and_the_purity_must_be_the_categorys_metal()
    {
        var zeroNet = await Save(Header(0.200m), Lines(new { stoneTypeId = _diamond, pieces = 1, weight = 1.000m, weightUnit = "CT" })); // 0.2 g of stone
        Assert.Equal((MessageCodes.NetWeightNotPositive, (string?)"header.grossWt"), Assert.Single(await Errors(zeroNet)));

        var silver = await Save(Header(1m, purity: _silverPurity));
        Assert.Equal((MessageCodes.PurityMetalMismatch, (string?)"header.purityId"), Assert.Single(await Errors(silver)));
    }

    [Fact]
    public async Task The_database_refuses_weights_that_do_not_add_up()
    {
        await using var conn = db.OpenClient(Client);
        await conn.OpenAsync();
        // fine_wt not round(net × touch / 100, 3)
        var fine = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync("""
            INSERT INTO inventory.tag (tag_no, branch_id, category_id, purity_id, touch_percent, gross_wt, stone_wt, net_wt, fine_wt, making_type, making_value, received_on)
            VALUES (@No, @B, @C, @P, 91.6, 5, 0, 5, 4.579, 'FIXED', 0, CURRENT_DATE)
            """, new { No = $"X{_prefix}", B = Client.HomeBranchId, C = _category, P = _purity }));
        Assert.Equal("ck_tag_fine", fine.ConstraintName);

        // stone_wt 1 g with no stone lines: refused at COMMIT by the deferred check.
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("""
            INSERT INTO inventory.tag (tag_no, branch_id, category_id, purity_id, touch_percent, gross_wt, stone_wt, net_wt, fine_wt, making_type, making_value, received_on)
            VALUES (@No, @B, @C, @P, 91.6, 5, 1, 4, 3.664, 'FIXED', 0, CURRENT_DATE)
            """, new { No = $"Y{_prefix}", B = Client.HomeBranchId, C = _category, P = _purity }, tx);
        var total = await Assert.ThrowsAsync<PostgresException>(() => tx.CommitAsync());
        Assert.Equal(PostgresErrorMap.TagStoneTotalMismatch, total.SqlState);
    }

    // ---- HUID ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_huid_cannot_be_on_two_in_stock_tags_and_a_missing_huid_is_only_a_warning()
    {
        var huid = Huid();
        var first = (await SaveOk(Header(2m), huids: Lines(new { huid = huid.ToLowerInvariant() }))).Tag; // stored upper-case
        Assert.Equal(huid, Assert.Single(first.Huids).Huid);

        var second = await Save(Header(3m), huids: Lines(new { huid = Huid() }, new { huid }));
        Assert.Equal((MessageCodes.HuidDuplicate, (string?)"huids.add[1].huid"), Assert.Single(await Errors(second)));

        var bad = await Save(Header(3m), huids: Lines(new { huid = "AB12" }));
        Assert.Equal((MessageCodes.HuidInvalid, (string?)"huids.add[0].huid"), Assert.Single(await Errors(bad)));

        // No HUID: saved, with a warning.
        var noHuid = await SaveOk(Header(3m));
        Assert.Equal([MessageCodes.HuidMissing], noHuid.Warnings);

        // Once the first tag is removed, its HUID may go on another piece.
        var removed = await _http.SendJsonAsync($"/api/stock/tags/{first.Id}/remove", new { rowVersion = first.RowVersion, reason = "Melted" }, _owner);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        await SaveOk(Header(3m), huids: Lines(new { huid }));

        // And the database itself refuses a second IN_STOCK copy (the partial unique index), whatever the API does.
        await using var conn = db.OpenClient(Client);
        var raw = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(
            "INSERT INTO inventory.tag_huid (tag_id, huid) VALUES (@T, @H)", new { T = noHuid.Tag.Id, H = huid }));
        Assert.Equal("ux_tag_huid_in_stock", raw.ConstraintName);
    }

    // ---- cost ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Cost_is_not_sent_to_a_cashier_at_all_and_a_cashier_cannot_sort_by_it()
    {
        var tag = (await SaveOk(Header(2m, cost: 12345.50m))).Tag;
        Assert.Equal(12345.50m, tag.CostAmount);

        var cashierGet = await (await _http.SendJsonAsync($"/api/stock/tags/{tag.Id}", null, _cashier, HttpMethod.Get)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("costAmount", cashierGet, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(tag.TagNo, cashierGet);

        var listBody = new { filters = new { tagNo = new { op = "eq", value = tag.TagNo } } };
        var cashierList = await (await _http.SendJsonAsync("/api/stock/tags/list", listBody, _cashier)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("costAmount", cashierList, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(tag.TagNo, cashierList);

        var sortByCost = await _http.SendJsonAsync("/api/stock/tags/list", new { sort = new[] { new { field = "costAmount", dir = "desc" } } }, _cashier);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sortByCost.StatusCode);

        // The auditor may see it (read-only).
        var auditor = await (await _http.SendJsonAsync($"/api/stock/tags/{tag.Id}", null, _auditor, HttpMethod.Get)).ReadAsync<TagDto>();
        Assert.Equal(12345.50m, auditor.Data!.CostAmount);
    }

    // ---- finding a tag by its number ---------------------------------------------------------------------------

    [Fact]
    public async Task A_tag_typed_in_lower_case_is_found_by_its_number()
    {
        var tag = (await SaveOk(Header(2m))).Tag;
        var response = await _http.SendJsonAsync($"/api/stock/tags/by-no/{tag.TagNo.ToLowerInvariant()}", null, _cashier, HttpMethod.Get);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal(tag.Id, (await response.ReadAsync<TagDto>()).Data!.Id);
    }

    /// <summary>
    /// The counter's lookup and the bills list's tag filter use the unique index on tag_no; <c>upper(tag_no)</c> could
    /// not, and read every tag of the branch.
    /// </summary>
    [Theory]
    [InlineData("counter")]
    [InlineData("bills list")]
    public async Task Finding_a_tag_by_number_uses_the_unique_index(string where)
    {
        await using var conn = db.OpenClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        // A shop's worth of tags, so the planner has a choice; all of it (statistics included) is rolled back.
        await conn.ExecuteAsync("""
            INSERT INTO inventory.tag (tag_no, branch_id, category_id, purity_id, touch_percent, gross_wt, stone_wt, net_wt, fine_wt, making_type, making_value, received_on)
            SELECT @Prefix || lpad(n::text, 5, '0'), @Branch, @Category, @Purity, 91.6, 5, 0, 5, 4.58, 'FIXED', 100, CURRENT_DATE
            FROM generate_series(1, 5000) n;
            ANALYZE inventory.tag;
            """, new { Prefix = _prefix, Branch = Client.HomeBranchId, Category = _category, Purity = _purity }, tx);
        var sql = where == "counter"
            ? TagQueries.HeadByNo
            : $"SELECT i.id FROM sales.invoice i WHERE i.branch_id = @Branch AND {CaratFlow.Api.Sales.Invoices.InvoiceList.TagFilter}";
        var plan = string.Join('\n', await conn.QueryAsync<string>("EXPLAIN " + sql,
            new { Branch = Client.HomeBranchId, TagNo = $"{_prefix.ToLowerInvariant()}00042", f_tag = $"{_prefix}00042" }, tx));
        Assert.True(plan.Contains("tag_tag_no_key") && !plan.Contains("Seq Scan on tag t"), plan);
    }

    // ---- edit, movements, guards ------------------------------------------------------------------------------

    [Fact]
    public async Task A_weight_edit_writes_an_adjust_movement_and_stones_are_replaced_line_by_line()
    {
        var tag = (await SaveOk(Header(5m), Lines(new { stoneTypeId = _diamond, pieces = 1, weight = 0.5m, weightUnit = "CT" }))).Tag; // 0.1 g
        var line = Assert.Single(tag.Stones);

        var edited = (await SaveOk(
            Header(6m, tag.Id, tag.RowVersion),
            new
            {
                add = new[] { new { stoneTypeId = _pearl, pieces = 2, weight = 0.3m, weightUnit = "G" } },
                update = Array.Empty<object>(),
                delete = new[] { new { id = line.Id, rowVersion = line.RowVersion } },
            })).Tag;

        Assert.Equal(tag.TagNo, edited.TagNo);
        Assert.Equal((0.3m, 5.7m), (edited.StoneWt, edited.NetWt));
        Assert.Equal([MovementTypes.Entry, MovementTypes.Adjust], edited.Movements.Select(m => m.MovementType));
        var adjust = edited.Movements[1];
        Assert.Equal((1.0m, 0.8m), (adjust.GrossWt, adjust.NetWt)); // new minus old: 6 − 5, 5.7 − 4.9

        // An edit from a stale screen conflicts (D4).
        var stale = await Save(Header(7m, tag.Id, tag.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task Removed_and_sold_tags_cannot_be_edited_and_movements_are_append_only()
    {
        var tag = (await SaveOk(Header(2m))).Tag;
        var noReason = await _http.SendJsonAsync($"/api/stock/tags/{tag.Id}/remove", new { rowVersion = tag.RowVersion, reason = " " }, _owner);
        Assert.Equal((MessageCodes.RemoveReasonRequired, (string?)"reason"), Assert.Single(await Errors(noReason)));

        var removed = (await (await _http.SendJsonAsync($"/api/stock/tags/{tag.Id}/remove", new { rowVersion = tag.RowVersion, reason = "Broken clasp" }, _owner))
            .ReadAsync<TagMoveResponse>()).Data!;

        var edit = await Save(Header(3m, tag.Id, removed.RowVersion));
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        Assert.Equal(MessageCodes.TagNotEditable, (await Errors(edit))[0].Code);

        await using var conn = db.OpenClient(Client);
        var rawEdit = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync("UPDATE inventory.tag SET remarks = 'x' WHERE id = @Id", new { tag.Id }));
        Assert.Equal(PostgresErrorMap.TagNotEditable, rawEdit.SqlState);
        var rawDelete = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync("DELETE FROM inventory.tag WHERE id = @Id", new { tag.Id }));
        Assert.Equal(PostgresErrorMap.TagNotEditable, rawDelete.SqlState);

        foreach (var sql in new[] { "UPDATE inventory.stock_movement SET reason = 'x' WHERE tag_id = @Id", "DELETE FROM inventory.stock_movement WHERE tag_id = @Id" })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql, new { tag.Id }));
            Assert.Equal(PostgresErrorMap.StockMovementAppendOnly, ex.SqlState);
        }
        var movements = (await conn.QueryAsync<(string Type, string? Reason)>(
            "SELECT movement_type, reason FROM inventory.stock_movement WHERE tag_id = @Id ORDER BY id", new { tag.Id })).ToList();
        Assert.Equal([(MovementTypes.Entry, null), (MovementTypes.Remove, "Broken clasp")], movements);
    }

    [Fact]
    public async Task A_transfer_moves_the_tag_and_writes_one_movement()
    {
        var tag = (await SaveOk(Header(2m))).Tag;
        var same = await _http.SendJsonAsync($"/api/stock/tags/{tag.Id}/transfer", new { rowVersion = tag.RowVersion, toBranchId = Client.HomeBranchId }, _owner);
        Assert.Equal((MessageCodes.TransferBranchInvalid, (string?)"toBranchId"), Assert.Single(await Errors(same)));

        var moved = await _http.SendJsonAsync($"/api/stock/tags/{tag.Id}/transfer", new { rowVersion = tag.RowVersion, toBranchId = Client.OtherBranchId }, _owner);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        // Now another branch's tag: invisible here (D2).
        Assert.Equal(HttpStatusCode.NotFound, (await _http.SendJsonAsync($"/api/stock/tags/{tag.Id}", null, _owner, HttpMethod.Get)).StatusCode);
        await using var conn = db.OpenClient(Client);
        var row = await conn.QuerySingleAsync<(long? From, long? To)>(
            "SELECT from_branch_id, to_branch_id FROM inventory.stock_movement WHERE tag_id = @Id AND movement_type = 'TRANSFER'", new { tag.Id });
        Assert.Equal((Client.HomeBranchId, Client.OtherBranchId), (row.From!.Value, row.To!.Value));
    }

    [Fact]
    public async Task A_purity_in_use_keeps_its_touch()
    {
        await SaveOk(Header(1m));
        var change = await _http.SendJsonAsync("/api/purities/save", new
        {
            add = Array.Empty<object>(), delete = Array.Empty<object>(),
            update = new[] { new { id = _purity, name = "Test 22K", metalType = "GOLD", touchPercent = 91.7m, isActive = true, rowVersion = 1 } },
        }, _owner);
        Assert.Equal((MessageCodes.PurityInUse, (string?)"touchPercent"), Assert.Single(await Errors(change)));

        await using var conn = db.OpenClient(Client);
        var raw = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync("UPDATE core.metal_purities SET touch_percent = 91.7 WHERE id = @Id", new { Id = _purity }));
        Assert.Equal(PostgresErrorMap.PurityInUse, raw.SqlState);
    }

    // ---- the billing claim --------------------------------------------------------------------------------

    [Fact]
    public async Task Two_parallel_claims_of_one_tag_have_exactly_one_winner()
    {
        for (var round = 0; round < 5; round++)
        {
            var tag = (await SaveOk(Header(1m))).Tag;
            var results = await Task.WhenAll(Enumerable.Range(1, 2).Select(async bill =>
            {
                var clientDb = ClientDb();
                await using var scope = await clientDb.BeginWriteAsync();
                try
                {
                    await StockService(clientDb).ClaimAsync([new TagClaim(tag.Id, tag.RowVersion)], "test.bill", bill, scope);
                    await scope.CommitAsync();
                    return (Won: true, Code: (string?)null);
                }
                catch (AppException ex) { return (Won: false, Code: ex.Errors[0].MessageCode); }
            }));

            Assert.Single(results, r => r.Won);
            Assert.Single(results, r => !r.Won && r.Code == MessageCodes.TagNotAvailable);
            await using var conn = db.OpenClient(Client);
            Assert.Equal(TagStatus.Sold, await conn.ExecuteScalarAsync<string>("SELECT status FROM inventory.tag WHERE id = @Id", new { tag.Id }));
            Assert.Equal(1, await conn.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM inventory.stock_movement WHERE tag_id = @Id AND movement_type = 'SALE'", new { tag.Id }));
        }
    }

    [Fact]
    public async Task A_waiting_claim_wins_when_the_first_bill_rolls_back_and_loses_when_it_commits()
    {
        foreach (var firstCommits in new[] { true, false })
        {
            var tag = (await SaveOk(Header(1m))).Tag;
            var firstDb = ClientDb();
            var first = await firstDb.BeginWriteAsync();
            await StockService(firstDb).ClaimAsync([new TagClaim(tag.Id, tag.RowVersion)], "test.bill", 1, first); // holds the row lock

            var secondDb = ClientDb();
            var second = Task.Run(async () =>
            {
                await using var scope = await secondDb.BeginWriteAsync();
                var claimed = await StockService(secondDb).ClaimAsync([new TagClaim(tag.Id, tag.RowVersion)], "test.bill", 2, scope); // waits for `first`
                await scope.CommitAsync();
                return claimed;
            });
            await Task.Delay(300);
            Assert.False(second.IsCompleted); // blocked on the lock, not finished

            if (firstCommits) await first.CommitAsync();
            await first.DisposeAsync(); // without commit: rollback

            if (firstCommits)
            {
                var ex = await Assert.ThrowsAsync<AppException>(() => second);
                Assert.Equal((MessageCodes.TagNotAvailable, (object?)tag.TagNo), (ex.Errors[0].MessageCode, ex.Errors[0].Parameters!["tagNo"]));
            }
            else
            {
                Assert.Equal(tag.TagNo, Assert.Single(await second).TagNo);
            }
        }
    }

    [Fact]
    public async Task A_sold_tags_huid_is_free_again_and_its_stones_are_locked()
    {
        var huid = Huid();
        var tag = (await SaveOk(Header(1m), Lines(new { stoneTypeId = _pearl, pieces = 1, weight = 0.1m, weightUnit = "G" }), Lines(new { huid }))).Tag;
        var clientDb = ClientDb();
        await using (var scope = await clientDb.BeginWriteAsync())
        {
            await StockService(clientDb).ClaimAsync([new TagClaim(tag.Id, tag.RowVersion)], "test.bill", 9, scope);
            await scope.CommitAsync();
        }

        await using var conn = db.OpenClient(Client);
        Assert.False(await conn.ExecuteScalarAsync<bool>("SELECT in_stock FROM inventory.tag_huid WHERE tag_id = @Id", new { tag.Id }));
        var stoneEdit = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync("UPDATE inventory.tag_stone SET pieces = 2 WHERE tag_id = @Id", new { tag.Id }));
        Assert.Equal(PostgresErrorMap.TagNotEditable, stoneEdit.SqlState);

        await SaveOk(Header(1m), huids: Lines(new { huid })); // the sold piece left the shop: its HUID may be seen again
    }

    // ---- list ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_stock_list_totals_gross_net_and_fine_per_purity_over_all_matching_tags()
    {
        await SaveOk(Header(1.111m));
        await SaveOk(Header(2.222m));
        var body = new { filters = new { categoryId = new { op = "eq", value = _category }, status = new { op = "eq", value = "IN_STOCK" } }, page = new { index = 0, size = 1 } };
        var result = (await (await _http.SendJsonAsync("/api/stock/tags/list", body, _cashier)).ReadAsync<StockListResponse>()).Data!;

        Assert.Single(result.Rows); // one page of 1 …
        var total = Assert.Single(result.ByPurity); // … totals over both
        Assert.Equal((2, 3.333m, 3.333m), (total.Pieces, total.GrossWt, total.NetWt));
        Assert.Equal(1.018m + 2.035m, total.FineWt); // each tag's own rounded fine weight, summed
    }
}
