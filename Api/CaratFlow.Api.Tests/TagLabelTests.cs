using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>Tag labels (D26, migration 126) through the endpoints, with the API running as <c>caratflow_app</c> (D17).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class TagLabelTests(PostgresFixture db) : InvoiceTestBase(db)
{
    private const string Labels = "/api/stock/labels";
    private const string Counts = "/api/stock/counts";
    private string? _managerToken;

    // ---- printing ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_print_is_counted_and_answers_what_stands_on_the_label_and_nothing_else()
    {
        var tag = await NewTagAsync(12.345m, stoneWt: 0.25m, stoneAmount: 5000m);
        await SqlAsync("UPDATE inventory.tag SET cost_amount = 98765 WHERE id = @tag", new { tag });
        await SqlAsync("INSERT INTO inventory.tag_huid (tag_id, huid) VALUES (@tag, @A), (@tag, @B)", new { tag, A = $"A{_suffix[..5]}", B = $"B{_suffix[..5]}" });

        var answer = await PrintAsync((tag, 0));
        var label = Assert.Single(answer["labels"]!.AsArray())!;
        // The whole list of fields, and each value: a new one must be thought about here, because everything in it may end up
        // on paper. Never a search for "98765" in the answer's text: ids, times and trace ids can hold any digits.
        static IEnumerable<string> Fields(JsonNode node) => node.AsObject().Select(p => p.Key).Order();
        Assert.Equal(["copyNo", "grossWt", "huids", "netWt", "purityCode", "stoneWt", "tagId", "tagNo"], Fields(label));
        Assert.Equal(["format", "labels", "printedAt", "printedBy", "shopName"], Fields(answer));
        Assert.Equal(["gapMm", "heightMm", "part1", "part2", "part2Turned", "preset", "widthMm"], Fields(answer["format"]!));
        Assert.Equal((tag, await TagNoAsync(tag), await PurityCodeAsync(tag)), ((long)label["tagId"]!, (string)label["tagNo"]!, (string)label["purityCode"]!));
        Assert.Equal((12.345m, 0.25m, 12.095m, 1), ((decimal)label["grossWt"]!, (decimal)label["stoneWt"]!, (decimal)label["netWt"]!, (int)label["copyNo"]!));
        Assert.Equal([$"A{_suffix[..5]}", $"B{_suffix[..5]}"], label["huids"]!.AsArray().Select(h => (string)h!));
        Assert.Equal("81X12", (string)answer["format"]!["preset"]!); // nothing set up yet
        Assert.Equal($"DB{_suffix}", (string)answer["shopName"]!);

        // The next one says how many there were; the tag shows both, newest first.
        Assert.Equal(2, (int)(await PrintAsync((tag, 1)))["labels"]![0]!["copyNo"]!);
        var shown = await TagAsync(tag, await ManagerAsync());
        Assert.Equal([2, 1], shown["labels"]!.AsArray().Select(l => (int)l!["copyNo"]!));
        Assert.False(string.IsNullOrEmpty((string)shown["labels"]![0]!["printedBy"]!));
        Assert.False((bool)shown["labelOutdated"]!);
    }

    [Fact]
    public async Task Who_may_add_tags_may_print_and_only_who_may_read_counts_sees_the_prints()
    {
        var tag = await NewTagAsync(5m);
        var printed = 0;
        foreach (var (login, may) in new[]
        {
            (RoleLogins.Owner, true), (RoleLogins.Admin, true), (RoleLogins.Manager, true), (RoleLogins.Cashier, false), (RoleLogins.Auditor, false), (RoleLogins.Staff, false),
        })
        {
            var token = await SignInAsync(login, _branch);
            var expected = may ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
            Assert.Equal(expected, (await _http.SendJsonAsync($"{Labels}/check", new { reprints = false }, token)).StatusCode);
            Assert.Equal(expected, (await SendPrintAsync(token, (tag, printed))).StatusCode);
            Assert.Equal(expected, (await _http.SendJsonAsync($"{Labels}/settings", null, token, HttpMethod.Get)).StatusCode);
            // Saving without a body's content: allowed roles get as far as the check of the fields.
            Assert.Equal(may ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.Forbidden, (await _http.SendJsonAsync($"{Labels}/settings", new { }, token)).StatusCode);
            if (may) printed++;
        }
        Assert.Equal(3, await PrintsAsync(tag));

        Assert.Equal(3, (await TagAsync(tag, await SignInAsync(RoleLogins.Auditor, _branch)))["labels"]!.AsArray().Count);
        foreach (var login in new[] { RoleLogins.Cashier, RoleLogins.Staff })
        {
            // Not hidden on the screen but absent from the answer.
            var shown = await TagAsync(tag, await SignInAsync(login, _branch));
            Assert.DoesNotContain(shown.AsObject(), p => p.Key.Contains("label", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task Another_branch_a_sold_piece_and_an_unknown_one_print_nothing_at_all()
    {
        var other = await NewBranchAsync($"OB{_suffix}", "24");
        var (mine, foreign, sold) = (await NewTagAsync(5m), await NewTagAsync(5m, branch: other), await NewTagAsync(5m));
        await SqlAsync("UPDATE inventory.tag SET status = 'SOLD' WHERE id = @sold", new { sold });

        await RefusedAsync(await SendPrintAsync(await ManagerAsync(), (mine, 0), (foreign, 0)), HttpStatusCode.NotFound, MessageCodes.TagNotFound);
        await RefusedAsync(await SendPrintAsync(await ManagerAsync(), (mine, 0), (long.MaxValue, 0)), HttpStatusCode.NotFound, MessageCodes.TagNotFound);
        var refused = await RefusedAsync(await SendPrintAsync(await ManagerAsync(), (mine, 0), (sold, 0)), HttpStatusCode.Conflict, MessageCodes.LabelNotInStock);
        Assert.Contains(await TagNoAsync(sold), refused.Text);
        Assert.DoesNotContain(await TagNoAsync(mine), refused.Text);
        foreach (var tag in new[] { mine, foreign, sold }) Assert.Equal(0, await PrintsAsync(tag));

        // The list of the branch leaves both out, and says how many are sold.
        var check = await CheckAsync();
        Assert.Equal((1, 0, 1), Numbers(check));
        Assert.Equal([mine], Items(check).Select(i => i.Tag));
    }

    [Fact]
    public async Task Two_hundred_labels_at_once_by_tag_number_then_none_is_left()
    {
        var tags = new List<long>();
        for (var i = 0; i < 200; i++) tags.Add(await NewTagAsync(200m - i / 2 * 0.5m));
        // Whatever the list is sorted by: only then can a jammed roll be continued with a range of numbers.
        var check = await CheckAsync(sort: new[] { new { field = "grossWt", dir = "asc" } });
        Assert.Equal((200, 0, 0), Numbers(check));

        var answer = await PrintAsync(Items(check));
        var labels = answer["labels"]!.AsArray();
        Assert.Equal(200, labels.Count);
        Assert.Equal(Items(check).Select(i => i.Tag), labels.Select(l => (long)l!["tagId"]!));
        var numbers = labels.Select(l => (string)l!["tagNo"]!).ToList();
        Assert.Equal(numbers.Order(StringComparer.Ordinal), numbers);
        Assert.Equal((numbers[0], numbers[^1]), ((string)check["firstTagNo"]!, (string)check["lastTagNo"]!));

        // The roll stopped after 40: the range from the first missing number, typed in small letters, with reprints.
        var rest = await CheckAsync(reprints: true, filters: new { tagNo = new { op = "between", value = numbers[40].ToLowerInvariant(), value2 = numbers[^1].ToLowerInvariant() } });
        Assert.Equal((0, 160, 0), Numbers(rest));
        Assert.Equal(Items(check).Skip(40).Select(i => i.Tag), Items(rest).Select(i => i.Tag));
        Assert.Equal((numbers[40], numbers[^1]), ((string)rest["firstTagNo"]!, (string)rest["lastTagNo"]!));

        // By default a piece gets no second label; with reprints each says it has one.
        Assert.Equal((0, 200, 0), Numbers(await CheckAsync()));
        var none = await CheckAsync();
        Assert.Empty(Items(none));
        Assert.Null(none["firstTagNo"]);
        Assert.All(Items(await CheckAsync(reprints: true)), i => Assert.Equal(1, i.Before));

        // The list's filter counts too.
        var filters = new { grossWt = new { op = "gt", value = 199m } };
        Assert.Equal((0, 4, 0), Numbers(await CheckAsync(filters: filters)));
    }

    [Fact]
    public async Task More_than_the_limit_the_same_piece_twice_and_an_empty_list_are_refused()
    {
        var tag = await NewTagAsync(5m);
        var many = Enumerable.Range(0, 501).Select(i => ((long)i, 0)).ToArray();
        await RefusedAsync(await SendPrintAsync(await ManagerAsync(), many), HttpStatusCode.UnprocessableEntity, MessageCodes.LabelTooMany);
        foreach (var items in new[] { [], new[] { (tag, 0), (tag, 1) } })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendPrintAsync(await ManagerAsync(), items)).StatusCode);
        Assert.Equal(0, await PrintsAsync(tag));
    }

    [Fact]
    public async Task Two_people_printing_the_same_piece_get_one_label_and_the_other_is_told()
    {
        var admin = await SignInAsync(RoleLogins.Admin, _branch);
        var manager = await ManagerAsync();
        var (tag, untouched) = (await NewTagAsync(5m), await NewTagAsync(5m));

        // Both must be waiting for the tag before either can go on.
        await using var holder = Db.OpenClient(Client);
        await holder.OpenAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await holder.ExecuteAsync("SELECT 1 FROM inventory.tag WHERE id = @tag FOR UPDATE", new { tag }, tx);
        var both = new[] { SendPrintAsync(manager, (tag, 0), (untouched, 0)), SendPrintAsync(admin, (untouched, 0), (tag, 0)) };
        await WaitForLocksAsync(2, both);
        await tx.CommitAsync();
        var responses = await Task.WhenAll(both);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        var refused = await RefusedAsync(responses.Single(r => r.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, MessageCodes.LabelPrintedMeanwhile);
        Assert.Contains(await TagNoAsync(tag), refused.Text);
        // One each, not two: the loser wrote nothing.
        Assert.Equal((1, 1), (await PrintsAsync(tag), await PrintsAsync(untouched)));
    }

    [Fact]
    public async Task Labels_and_a_sale_of_the_same_pieces_wait_for_each_other_but_never_deadlock()
    {
        var (first, last) = (await NewTagAsync(2m), await NewTagAsync(3m));
        var body = JsonSerializer.SerializeToNode(Bill(first, last), JsonSerializerOptions.Web)!;
        body["payments"] = new JsonArray(new JsonObject
        {
            ["mode"] = "CARD", ["amount"] = (decimal)(await OkAsync("calculate", body))["bill"]!["totals"]!["netPayable"]!,
        });
        var held = (await OkAsync("save", body))["bill"]!;

        // Both get stuck at the first piece. Had the print locked its pieces in the order they came, it would hold the last
        // one by now; the sale would take the first and wait for the last, and the print for the first: a deadlock.
        await using var holder = Db.OpenClient(Client);
        await holder.OpenAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await holder.ExecuteAsync("SELECT 1 FROM inventory.tag WHERE id = @first FOR UPDATE", new { first }, tx);
        var print = SendPrintAsync(await ManagerAsync(), (last, 0), (first, 0));
        var post = _http.SendJsonAsync($"{Base}/{(long)held["id"]!}/post", new { rowVersion = (int)held["rowVersion"]! }, _token);
        await WaitForLocksAsync(2, print, post);
        await tx.CommitAsync();

        await DataAsync(await post); // the sale always goes through
        var printed = (await print).StatusCode == HttpStatusCode.OK;
        if (!printed) await RefusedAsync(await print, HttpStatusCode.Conflict, MessageCodes.LabelNotInStock);
        // Both labels, or none when the sale was first.
        Assert.Equal(printed ? (1, 1) : (0, 0), (await PrintsAsync(first), await PrintsAsync(last)));
    }

    // ---- append-only ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_stored_print_can_be_neither_changed_nor_deleted()
    {
        var tag = await NewTagAsync(5m);
        await PrintAsync((tag, 0));
        // The API's login has no right to; the owner's is stopped by the trigger.
        foreach (var (owner, state) in new[] { (false, "42501"), (true, "CFS10") })
        {
            await DbRefusesAsync(state, "UPDATE inventory.tag_label_print SET printed_by = printed_by WHERE tag_id = @tag", tag, owner);
            await DbRefusesAsync(state, "DELETE FROM inventory.tag_label_print WHERE tag_id = @tag", tag, owner);
            await DbRefusesAsync(state, "TRUNCATE inventory.tag_label_print", tag, owner);
        }
        await DbRefusesAsync("42501", "DELETE FROM inventory.tag_label_setting", tag, owner: false);
        Assert.Equal(1, await PrintsAsync(tag));
    }

    // ---- out of date ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_label_is_out_of_date_only_when_something_on_it_changed()
    {
        var tag = await NewTagAsync(5m);
        await PrintAsync((tag, 0));
        async Task<bool> Outdated() => (bool)(await TagAsync(tag, await ManagerAsync()))["labelOutdated"]!;

        await SqlAsync("UPDATE inventory.tag SET cost_amount = 1000, remarks = 'Window' WHERE id = @tag", new { tag });
        Assert.False(await Outdated()); // another row_version, the same label
        await SqlAsync("UPDATE inventory.tag SET gross_wt = 6, net_wt = 6, fine_wt = 5.496 WHERE id = @tag", new { tag });
        Assert.True(await Outdated());
        await PrintAsync((tag, 1));
        Assert.False(await Outdated());

        // A HUID on its own, saved as the tag screen saves it.
        var shown = await TagAsync(tag, await ManagerAsync());
        await DataAsync(await _http.SendJsonAsync("/api/stock/tags/save", new
        {
            header = new { id = tag, rowVersion = (int)shown["rowVersion"]!, categoryId = _category, purityId = _purity, grossWt = 6m, makingType = "FIXED", makingValue = 100m },
            huids = new { add = new[] { new { huid = $"H{_suffix[..5]}" } } },
        }, await ManagerAsync()));
        Assert.True(await Outdated());
    }

    // ---- stock count (D20) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_count_lists_reprinted_labels_and_later_prints_never_change_it()
    {
        var manager = await ManagerAsync();
        var (once, twice, thrice, gone) = (await NewTagAsync(5m), await NewTagAsync(5m), await NewTagAsync(5m), await NewTagAsync(5m));
        foreach (var t in new[] { once, twice, thrice, gone }) await PrintAsync((t, 0));
        await PrintAsync((thrice, 1));
        await PrintAsync((twice, 1), (gone, 1));

        var count = (long)(await DataAsync(await _http.SendJsonAsync($"{Counts}/start", new { }, manager)))["head"]!["id"]!;
        foreach (var t in new[] { once, twice, thrice })
            await DataAsync(await _http.SendJsonAsync($"{Counts}/{count}/scans", new { scanKey = Guid.NewGuid(), code = await TagNoAsync(t), typed = false, waitedMs = 0 }, _token));
        await PrintAsync((thrice, 2)); // during the count: still in it, and now the newest
        await DataAsync(await _http.SendJsonAsync($"{Counts}/{count}/close", new { }, manager));

        async Task<(string, string, string)> Stored() => (
            (await GetTextAsync($"{Counts}/{count}")), await GroupAsync("RELABELLED"), await GroupAsync("MISSING"));
        async Task<string> GroupAsync(string group) =>
            (await DataAsync(await _http.SendJsonAsync($"{Counts}/{count}/pieces", new { group, page = new { index = 0, size = 50 } }, manager))).ToJsonString();

        var before = await Stored();
        Assert.Equal(2, (int)JsonNode.Parse(before.Item1)!["relabelled"]!);
        var rows = JsonNode.Parse(before.Item2)!.AsArray();
        Assert.Equal([(thrice, 3), (twice, 2)], rows.Select(r => ((long)r!["tagId"]!, (int)r["labelPrints"]!)));
        Assert.False(string.IsNullOrEmpty((string)rows[0]!["labelLastBy"]!));
        // A missing piece shows its labels as well, in its own group.
        Assert.Equal(2, (int)Assert.Single(JsonNode.Parse(before.Item3)!.AsArray())!["labelPrints"]!);

        await PrintAsync((once, 1));
        await PrintAsync((twice, 2), (gone, 2));
        Assert.Equal(before, await Stored());
    }

    // ---- settings ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_shops_label_is_checked_stored_per_branch_and_used_by_the_next_print()
    {
        var other = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"OB{_suffix}", "24"));
        var stored = await SettingsAsync(await ManagerAsync());
        Assert.Equal((0, "81X12", 3), ((int)stored["rowVersion"]!, (string)stored["format"]!["preset"]!, stored["presets"]!.AsArray().Count));

        // A ready-made size keeps its own numbers, whatever came with it.
        var format = stored["format"]!.DeepClone();
        (format["preset"], format["widthMm"], format["gapMm"]) = ("100X15", 33m, 2.5m);
        var saved = await DataAsync(await SaveAsync(format, "  Ganesh  ", 0));
        Assert.Equal((100m, 2.5m, "Ganesh", 1), ((decimal)saved["format"]!["widthMm"]!, (decimal)saved["format"]!["gapMm"]!, (string)saved["shopName"]!, (int)saved["rowVersion"]!));

        // Two people: the second one saves from an old screen.
        await RefusedAsync(await SaveAsync(format, "Other", 0), HttpStatusCode.Conflict, MessageCodes.ConcurrencyConflict);

        // An own size: each wrong number at its field.
        var own = saved["format"]!.DeepClone();
        own["preset"] = "OWN";
        async Task WrongAsync(string field, string code, Action<JsonNode> change)
        {
            var wrong = own.DeepClone();
            change(wrong);
            var message = await RefusedAsync(await SaveAsync(wrong, null, 1), HttpStatusCode.UnprocessableEntity, code);
            Assert.Equal(field, message.Field);
        }
        await WrongAsync("heightMm", MessageCodes.LabelSizeInvalid, f => { f["heightMm"] = 90m; });
        await WrongAsync("part1W", MessageCodes.LabelSizeInvalid, f => f["part1"]!["w"] = 10m);
        await WrongAsync("part2W", MessageCodes.LabelPartOutside, f => f["part2"]!["w"] = 80m);
        await WrongAsync("part2X", MessageCodes.LabelPartOutside, f => f["part2"]!["x"] = 20m); // over part 1

        own["part1"]!["w"] = 28.5m;
        Assert.Equal(2, (int)(await DataAsync(await SaveAsync(own, "Ganesh", 1)))["rowVersion"]!);
        var answer = await PrintAsync((await NewTagAsync(5m), 0));
        Assert.Equal(("OWN", 28.5m, "Ganesh"), ((string)answer["format"]!["preset"]!, (decimal)answer["format"]!["part1"]!["w"]!, (string)answer["shopName"]!));

        Assert.Equal(0, (int)(await SettingsAsync(other))["rowVersion"]!); // the other branch still has the default
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private async Task<string> ManagerAsync() => _managerToken ??= await SignInAsync(RoleLogins.Manager, _branch);

    private Task<HttpResponseMessage> SendPrintAsync(string token, params (long Tag, int Before)[] items) =>
        _http.SendJsonAsync($"{Labels}/print", new { items = items.Select(i => new { tagId = i.Tag, printedBefore = i.Before }) }, token);

    private async Task<JsonNode> PrintAsync(params (long Tag, int Before)[] items) => await DataAsync(await SendPrintAsync(await ManagerAsync(), items));

    private async Task<JsonNode> CheckAsync(bool reprints = false, object? sort = null, object? filters = null) =>
        await DataAsync(await _http.SendJsonAsync($"{Labels}/check", new { query = new { sort, filters }, reprints }, await ManagerAsync()));

    private static (int, int, int) Numbers(JsonNode check) => ((int)check["without"]!, (int)check["with"]!, (int)check["notInStock"]!);
    private static (long Tag, int Before)[] Items(JsonNode check) =>
        check["items"]!.AsArray().Select(i => ((long)i!["tagId"]!, (int)i["printedBefore"]!)).ToArray();

    private async Task<JsonNode> TagAsync(long tag, string token) => await DataAsync(await _http.SendJsonAsync($"/api/stock/tags/{tag}", null, token, HttpMethod.Get));
    private async Task<string> GetTextAsync(string url) => (await DataAsync(await _http.SendJsonAsync(url, null, await ManagerAsync(), HttpMethod.Get))).ToJsonString();
    private async Task<JsonNode> SettingsAsync(string token) => await DataAsync(await _http.SendJsonAsync($"{Labels}/settings", null, token, HttpMethod.Get));
    private async Task<HttpResponseMessage> SaveAsync(JsonNode format, string? shopName, int rowVersion) =>
        await _http.SendJsonAsync($"{Labels}/settings", new { format, shopName, rowVersion }, await ManagerAsync());

    private async Task SqlAsync(string sql, object args)
    {
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync(sql, args);
    }

    private async Task<int> PrintsAsync(long tag)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM inventory.tag_label_print WHERE tag_id = @tag", new { tag });
    }

    private async Task<string> TagNoAsync(long tag)
    {
        await using var conn = Db.OpenClient(Client);
        return (await conn.ExecuteScalarAsync<string>("SELECT tag_no FROM inventory.tag WHERE id = @tag", new { tag }))!;
    }

    private async Task<string> PurityCodeAsync(long tag)
    {
        await using var conn = Db.OpenClient(Client);
        return (await conn.ExecuteScalarAsync<string>("SELECT m.code FROM inventory.tag t JOIN core.metal_purities m ON m.id = t.purity_id WHERE t.id = @tag", new { tag }))!;
    }

    private static async Task<ApiMessage> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.Equal(code, message.Code);
        Assert.NotEqual(code, message.Text); // it has a seeded text
        Assert.DoesNotContain("{{", message.Text);
        return message;
    }

    private async Task DbRefusesAsync(string state, string sql, long tag, bool owner)
    {
        await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
        var error = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql, new { tag }));
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }

    private async Task WaitForLocksAsync(int waiting, params Task[] running)
    {
        await using var monitor = Db.OpenClient(Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await monitor.ExecuteScalarAsync<int>(
                   "SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < waiting)
        {
            Assert.False(running.Any(r => r.IsCompleted), "It finished without waiting.");
            await Task.Delay(10, timeout.Token);
        }
    }
}
