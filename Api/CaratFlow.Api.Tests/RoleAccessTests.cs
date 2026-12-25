using System.Collections.Concurrent;
using System.Net;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Every role against every action, over HTTP. <see cref="Allowed"/> is the approved role × action table: a role
/// gets exactly those actions and 403 PERMISSION_DENIED for every other one. Change the table here and in
/// <c>RolePermissions</c> together.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RoleAccessTests(PostgresFixture db) : IAsyncLifetime
{
    public enum Act
    {
        SessionMe, Lookup,
        RatesList, RatesGet, RatesHistory, RatesAdd, RatesAddAllBranches,
        PartiesList, PartiesGet, PartiesAdd, PartiesAddWithLimits, PartiesEdit, PartiesEditLimits, PartiesDeactivate,
        Void,
        UsersList, UsersGet,
        AuditHistory,
        StockList, StockGet, StockSave, StockRemove, PurityList, PuritySave, CategorySave, StoneTypeSave,
        SalesGet, SalesDrafts, SalesCalculate, SalesSave, SalesDelete, SalesPost,
        EstimatesList, EstimatesGet, EstimatesSave, EstimatesPrint, EstimatesForBill,
        CountOpen, CountScan, CountStart, CountClose, CountCancel, CountList, CountGet, CountPieces,
        UdhaarBrief, UdhaarAccount, UdhaarOwing, UdhaarReceive, UdhaarReceiptGet, UdhaarCorrect, UdhaarPayBack, UdhaarOpening, UdhaarOpeningCorrect,
    }

    private static readonly Act[] ReadOnly =
        [Act.SessionMe, Act.Lookup, Act.RatesList, Act.RatesGet, Act.RatesHistory, Act.PartiesList, Act.PartiesGet,
         Act.StockList, Act.StockGet, Act.PurityList, Act.SalesGet, Act.SalesDrafts, Act.EstimatesList, Act.EstimatesGet];

    /// <summary>Everyone at the counter, but not AUDITOR.</summary>
    private static readonly Act[] Billing = [Act.SalesCalculate, Act.SalesSave, Act.SalesDelete, Act.SalesPost,
        Act.EstimatesSave, Act.EstimatesPrint, Act.EstimatesForBill];

    private static readonly Act[] ManagerWrites =
        [Act.RatesAdd, Act.PartiesAdd, Act.PartiesAddWithLimits, Act.PartiesEdit, Act.PartiesEditLimits, Act.PartiesDeactivate,
         Act.StockSave, Act.StockRemove, Act.CategorySave, Act.StoneTypeSave, .. Billing];

    /// <summary>Stock counts (D20): a cashier scans, only these start and end one, and an auditor looks.</summary>
    private static readonly Act[] CountScanning = [Act.CountOpen, Act.CountScan];
    private static readonly Act[] CountLooking = [Act.CountList, Act.CountGet, Act.CountPieces];
    private static readonly Act[] CountManaging = [.. CountScanning, Act.CountStart, Act.CountClose, Act.CountCancel, .. CountLooking];

    /// <summary>Customers' accounts (D24): the counter sees one customer and takes money, the list of all who owe is not for it.</summary>
    private static readonly Act[] UdhaarLooking = [Act.UdhaarBrief, Act.UdhaarAccount, Act.UdhaarReceiptGet];
    private static readonly Act[] UdhaarManaging = [.. UdhaarLooking, Act.UdhaarReceive, Act.UdhaarOwing, Act.UdhaarCorrect, Act.UdhaarPayBack];
    private static readonly Act[] UdhaarAll = [.. UdhaarManaging, Act.UdhaarOpening, Act.UdhaarOpeningCorrect];

    /// <summary>Read-only user endpoints; saves and resets per role are in UserAdminTests.</summary>
    private static readonly Act[] UsersRead = [Act.UsersList, Act.UsersGet];

    /// <summary>The approved table.</summary>
    private static readonly Dictionary<string, Act[]> Allowed = new()
    {
        [RoleLogins.Owner] = [.. ReadOnly, .. ManagerWrites, Act.RatesAddAllBranches, Act.Void, .. UsersRead, Act.AuditHistory, Act.PuritySave, .. CountManaging, .. UdhaarAll],
        [RoleLogins.Admin] = [.. ReadOnly, .. ManagerWrites, Act.RatesAddAllBranches, .. UsersRead, Act.AuditHistory, Act.PuritySave, .. CountManaging, .. UdhaarAll],
        [RoleLogins.Manager] = [.. ReadOnly, .. ManagerWrites, .. CountManaging, .. UdhaarManaging],
        [RoleLogins.Cashier] = [.. ReadOnly, Act.PartiesAdd, Act.PartiesEdit, .. Billing, .. CountScanning, .. UdhaarLooking, Act.UdhaarReceive],
        [RoleLogins.Auditor] = [.. ReadOnly, Act.AuditHistory, .. CountLooking, .. UdhaarLooking, Act.UdhaarOwing],
        [RoleLogins.Staff] = ReadOnly, // unknown role → read-only
    };

    public static TheoryData<string, Act> Cases()
    {
        var data = new TheoryData<string, Act>();
        foreach (var login in Allowed.Keys)
            foreach (var act in Enum.GetValues<Act>())
                data.Add(login, act);
        return data;
    }

    // xUnit makes a new instance per row: tokens are kept per login for the whole run (30 min is plenty).
    private static readonly ConcurrentDictionary<string, string> Tokens = new();

    private readonly HttpClient _http = db.App.CreateClient();
    private TestClient Client => db.ClientA;
    private long _purity, _rate, _party;
    private int _partyVersion;

    public async Task InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await using var conn = db.OpenClient(Client);
        _purity = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.metal_purities (code, name, metal_type, touch_percent) VALUES (@C, 'Role 22K', 'GOLD', 91.6) RETURNING id
            """, new { C = $"R{suffix}" });
        _rate = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.daily_rates (branch_id, purity_id, effective_from, sell_rate_per_gram, buy_rate_per_gram)
            VALUES (NULL, @P, NOW() - INTERVAL '1 day', 100, 90) RETURNING id
            """, new { P = _purity });
        (_party, _partyVersion) = await conn.QuerySingleAsync<(long, int)>("""
            INSERT INTO core.parties (party_code, name, is_customer, credit_limit_inr, metal_limit_grams)
            VALUES (@C, 'Role party', TRUE, 5000, 10) RETURNING id, row_version
            """, new { C = $"RP-{suffix}" });
        // Stock: a category with its own prefix and one IN_STOCK tag of the home branch (fresh per row: StockRemove).
        _category = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO inventory.item_category (code, name, metal_type, tag_prefix) VALUES (@C, 'Role ring', 'GOLD', 'ROLE') RETURNING id
            """, new { C = $"RC{suffix}" });
        _tag = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO inventory.tag (tag_no, branch_id, category_id, purity_id, touch_percent, gross_wt, stone_wt, net_wt, fine_wt,
                                       making_type, making_value, received_on)
            VALUES (@No, @B, @Cat, @P, 91.6, 5, 0, 5, 4.58, 'FIXED', 100, CURRENT_DATE) RETURNING id
            """, new { No = $"RT{suffix}", B = Client.HomeBranchId, Cat = _category, P = _purity });
        _draft = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO sales.invoice (branch_id, invoice_date, cust_state_code, is_inter_state, tax_rule_version)
            VALUES (@B, CURRENT_DATE, '24', FALSE, 'test') RETURNING id
            """, new { B = Client.HomeBranchId });
    }

    private long _category, _tag, _draft;

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_role_gets_exactly_the_approved_actions(string login, Act act)
    {
        var response = await PerformAsync(act, await TokenAsync(login));

        if (Allowed[login].Contains(act))
        {
            // No document type can be voided yet: the owner passes the permission check and then gets 404.
            // The empty test draft passes it too, and is then refused for its old version. No estimate has id 0, and an
            // empty one is refused by its checks: both come after the permission.
            var expected = act switch
            {
                Act.Void or Act.EstimatesGet or Act.EstimatesPrint or Act.EstimatesForBill => HttpStatusCode.NotFound,
                // No count has id 0, and no category: both are looked up after the permission. Nothing is really started.
                Act.CountScan or Act.CountClose or Act.CountCancel or Act.CountGet or Act.CountPieces => HttpStatusCode.NotFound,
                // No receipt has id 0; the others are empty and refused by their checks. All after the permission.
                Act.UdhaarReceiptGet or Act.UdhaarCorrect => HttpStatusCode.NotFound,
                Act.UdhaarReceive or Act.UdhaarPayBack or Act.UdhaarOpening or Act.UdhaarOpeningCorrect => HttpStatusCode.UnprocessableEntity,
                Act.SalesPost => HttpStatusCode.Conflict,
                Act.EstimatesSave or Act.CountStart => HttpStatusCode.UnprocessableEntity,
                _ => HttpStatusCode.OK,
            };
            Assert.True(response.StatusCode == expected, $"{login} {act}: expected {expected}, got {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }
        else
        {
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{login} {act}: expected 403, got {(int)response.StatusCode}");
            Assert.Equal(MessageCodes.PermissionDenied, (await response.ReadAsync<object>()).Messages.Single().Code);
        }
    }

    [Theory]
    [InlineData(RoleLogins.Manager, Act.RatesAddAllBranches, "allBranches")]
    [InlineData(RoleLogins.Cashier, Act.PartiesAddWithLimits, "creditLimitInr")]
    [InlineData(RoleLogins.Cashier, Act.PartiesEditLimits, "creditLimitInr")]
    [InlineData(RoleLogins.Cashier, Act.PartiesDeactivate, "isActive")]
    public async Task A_field_level_refusal_names_the_field_and_changes_nothing(string login, Act act, string field)
    {
        var response = await PerformAsync(act, await TokenAsync(login));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var message = (await response.ReadAsync<object>()).Messages.Single();
        Assert.Equal((MessageCodes.PermissionDenied, field), (message.Code, message.Field));

        await using var conn = db.OpenClient(Client);
        var party = await conn.QuerySingleAsync<(decimal Credit, bool Active, int Version)>(
            "SELECT credit_limit_inr, is_active, row_version FROM core.parties WHERE id = @Id", new { Id = _party });
        Assert.Equal((5000m, true, _partyVersion), party);
    }

    [Fact]
    public async Task Sign_in_and_session_tell_the_ui_what_the_role_may_do()
    {
        var login = await _http.LoginAsAsync(Client, RoleLogins.Manager);
        Assert.Equal("MANAGER", login.Role);
        Assert.Contains("rates.add", login.Permissions);
        Assert.DoesNotContain("rates.addAllBranches", login.Permissions);

        var me = (await (await _http.GetMeAsync(login.AccessToken)).ReadAsync<Core.Auth.SessionInfo>()).Data!;
        Assert.Equal(login.Permissions, me.Permissions);

        var staff = await _http.LoginAsAsync(Client, RoleLogins.Staff);
        Assert.Equal(["parties.view", "rates.view", "sales.view", "stock.view"], staff.Permissions);
    }

    private async Task<string> TokenAsync(string login)
    {
        if (Tokens.TryGetValue(login, out var token)) return token;
        token = (await _http.LoginAsAsync(Client, login)).AccessToken;
        return Tokens[login] = token;
    }

    private Task<HttpResponseMessage> PerformAsync(Act act, string token)
    {
        var code = $"RA-{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}";
        object NewParty(decimal credit) => new { partyCode = code, name = "Role new", isCustomer = true, isActive = true, creditLimitInr = credit, metalLimitGrams = 0m };
        object EditParty(decimal credit, bool active) => new
        {
            id = _party, name = "Role party", isCustomer = true, isActive = active,
            creditLimitInr = credit, metalLimitGrams = 10m, rowVersion = _partyVersion, panChanged = false,
        };
        object Add(object item) => new { add = new[] { item }, update = Array.Empty<object>(), delete = Array.Empty<object>() };
        object Update(object item) => new { add = Array.Empty<object>(), update = new[] { item }, delete = Array.Empty<object>() };

        return act switch
        {
            Act.SessionMe => _http.GetMeAsync(token),
            Act.Lookup => _http.SendJsonAsync("/api/lookup/party.any", new { text = "Role" }, token),
            Act.RatesList => _http.SendJsonAsync("/api/rates/list", new { }, token),
            Act.RatesGet => _http.SendJsonAsync($"/api/rates/{_rate}", null, token, HttpMethod.Get),
            Act.RatesHistory => _http.SendJsonAsync("/api/rates/history", new { purityId = _purity }, token),
            Act.AuditHistory => _http.SendJsonAsync("/api/audit/history", new { tableName = "core.parties" }, token),
            Act.RatesAdd => _http.SendJsonAsync("/api/rates/save", Add(new { purityId = _purity, sellRatePerGram = 101m, buyRatePerGram = 91m }), token),
            Act.RatesAddAllBranches => _http.SendJsonAsync("/api/rates/save",
                Add(new { purityId = _purity, sellRatePerGram = 102m, buyRatePerGram = 92m, allBranches = true }), token),
            Act.PartiesList => _http.SendJsonAsync("/api/parties/list", new { }, token),
            Act.PartiesGet => _http.SendJsonAsync($"/api/parties/{_party}", null, token, HttpMethod.Get),
            Act.PartiesAdd => _http.SendJsonAsync("/api/parties/save", Add(NewParty(0m)), token),
            Act.PartiesAddWithLimits => _http.SendJsonAsync("/api/parties/save", Add(NewParty(1000m)), token),
            Act.PartiesEdit => _http.SendJsonAsync("/api/parties/save", Update(EditParty(5000m, true)), token),
            Act.PartiesEditLimits => _http.SendJsonAsync("/api/parties/save", Update(EditParty(6000m, true)), token),
            Act.PartiesDeactivate => _http.SendJsonAsync("/api/parties/save", Update(EditParty(5000m, false)), token),
            Act.Void => _http.SendJsonAsync("/api/documents/sale.invoice/1/void", new { reason = "test", rowVersion = 1 }, token),
            Act.UsersList => _http.SendJsonAsync("/api/users/list", new { }, token),
            Act.UsersGet => _http.SendJsonAsync($"/api/users/{Client.UserId}", null, token, HttpMethod.Get),
            Act.StockList => _http.SendJsonAsync("/api/stock/tags/list", new { }, token),
            Act.StockGet => _http.SendJsonAsync($"/api/stock/tags/{_tag}", null, token, HttpMethod.Get),
            Act.StockSave => _http.SendJsonAsync("/api/stock/tags/save", new
            {
                header = new { categoryId = _category, purityId = _purity, grossWt = 2.5m, makingType = "FIXED", makingValue = 50m },
            }, token),
            Act.StockRemove => _http.SendJsonAsync($"/api/stock/tags/{_tag}/remove", new { rowVersion = 1, reason = "Damaged" }, token),
            Act.PurityList => _http.SendJsonAsync("/api/purities/list", new { }, token),
            Act.PuritySave => _http.SendJsonAsync("/api/purities/save",
                Update(new { id = _purity, name = "Role 22K renamed", metalType = "GOLD", touchPercent = 91.6m, isActive = true, rowVersion = 1 }), token),
            Act.CategorySave => _http.SendJsonAsync("/api/inventory/categories/save",
                Add(new { code, name = "Role cat", metalType = "GOLD", tagPrefix = "RC" }), token),
            Act.StoneTypeSave => _http.SendJsonAsync("/api/inventory/stone-types/save",
                Add(new { code, name = "Role stone", defaultUnit = "CT" }), token),
            Act.SalesGet => _http.SendJsonAsync($"/api/sales/invoices/{_draft}", null, token, HttpMethod.Get),
            Act.SalesDrafts => _http.SendJsonAsync("/api/sales/invoices/drafts/list", new { }, token),
            Act.SalesCalculate => _http.SendJsonAsync("/api/sales/invoices/calculate", new { lines = new[] { new { tagId = _tag, tagRowVersion = 1 } } }, token),
            Act.SalesSave => _http.SendJsonAsync("/api/sales/invoices/save", new { lines = new[] { new { tagId = _tag, tagRowVersion = 1 } } }, token),
            Act.SalesDelete => _http.SendJsonAsync($"/api/sales/invoices/{_draft}?rowVersion=1", null, token, HttpMethod.Delete),
            Act.SalesPost => _http.SendJsonAsync($"/api/sales/invoices/{_draft}/post", new { rowVersion = 99 }, token),
            Act.EstimatesList => _http.SendJsonAsync("/api/sales/estimates/list", new { }, token),
            Act.EstimatesGet => _http.SendJsonAsync("/api/sales/estimates/0", null, token, HttpMethod.Get),
            Act.EstimatesSave => _http.SendJsonAsync("/api/sales/estimates/save", new { }, token),
            Act.EstimatesPrint => _http.SendJsonAsync("/api/sales/estimates/0/print", null, token, HttpMethod.Get),
            Act.EstimatesForBill => _http.SendJsonAsync("/api/sales/estimates/0/for-bill", null, token, HttpMethod.Get),
            Act.CountOpen => _http.SendJsonAsync("/api/stock/counts/open", null, token, HttpMethod.Get),
            Act.CountScan => _http.SendJsonAsync("/api/stock/counts/0/scans", new { scanKey = Guid.NewGuid(), code = "X" }, token),
            Act.CountStart => _http.SendJsonAsync("/api/stock/counts/start", new { categoryId = 0 }, token),
            Act.CountClose => _http.SendJsonAsync("/api/stock/counts/0/close", new { }, token),
            Act.CountCancel => _http.SendJsonAsync("/api/stock/counts/0/cancel", new { reason = "test" }, token),
            Act.CountList => _http.SendJsonAsync("/api/stock/counts/list", new { }, token),
            Act.CountGet => _http.SendJsonAsync("/api/stock/counts/0", null, token, HttpMethod.Get),
            Act.CountPieces => _http.SendJsonAsync("/api/stock/counts/0/pieces", new { }, token),
            Act.UdhaarBrief => _http.SendJsonAsync($"/api/accounts/{_party}/brief", null, token, HttpMethod.Get),
            Act.UdhaarAccount => _http.SendJsonAsync($"/api/accounts/{_party}", null, token, HttpMethod.Get),
            Act.UdhaarOwing => _http.SendJsonAsync("/api/accounts/owing", new { }, token),
            Act.UdhaarReceive => _http.SendJsonAsync("/api/receipts", new { }, token),
            Act.UdhaarReceiptGet => _http.SendJsonAsync("/api/receipts/0", null, token, HttpMethod.Get),
            Act.UdhaarCorrect => _http.SendJsonAsync("/api/receipts/0/correct", new { receiptKey = Guid.NewGuid(), note = "test" }, token),
            Act.UdhaarPayBack => _http.SendJsonAsync("/api/receipts/pay-back", new { }, token),
            Act.UdhaarOpening => _http.SendJsonAsync($"/api/accounts/{_party}/opening", new { }, token),
            Act.UdhaarOpeningCorrect => _http.SendJsonAsync($"/api/accounts/{_party}/opening/correct", new { }, token),
            _ => throw new ArgumentOutOfRangeException(nameof(act)),
        };
    }
}
