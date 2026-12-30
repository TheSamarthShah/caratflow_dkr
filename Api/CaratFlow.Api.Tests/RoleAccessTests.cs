using System.Collections.Concurrent;
using System.Net;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.DependencyInjection;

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
        ImportSetup, ImportCheck, ImportRun, ImportList, ImportPieces,
        SummaryDay, SummarySettingsGet, SummarySettingsSave,
        LabelCheck, LabelPrint, LabelSettingsGet, LabelSettingsSave,
        // Added when the table was made to cover every endpoint (EveryEndpoint_has_a_rule_in_this_table).
        RatesCurrent, LookupResolve, PurityGet, CategoryList, CategoryGet, StoneTypeList, StoneTypeGet, StockByNo, StockTransfer,
        SalesList, SalesPrint, SalesVoid,
        UsersSave, UsersResetPassword, BranchesList, BranchesGet, BranchesSave,
        CashDay, CashCount, CashClose, CashMovementAdd, CashMovements, CashDays, CashDayReport,
        UdhaarBrief, UdhaarAccount, UdhaarOwing, UdhaarReceive, UdhaarReceiptGet, UdhaarCorrect, UdhaarPayBack, UdhaarOpening, UdhaarOpeningCorrect,
        UdhaarOfBill, UdhaarReceiptPrint,
        OldGoldWaiting, OldGoldCheck, OldGoldReason, OldGoldList, OldGoldGet, OldGoldSafe, OldGoldSend, OldGoldBatches, OldGoldBatchGet, OldGoldResult, OldGoldUse,
        PurchaseSetup, PurchaseSave, PurchaseList, PurchaseGet, PurchaseCancel, PurchaseLine, PurchaseLineClose, SupplierAccount,
        SupplierPay, SupplierCorrect, SupplierPaymentPrint, SupplierPaymentGet, SupplierPaymentList, SupplierDue, SupplierOpening, SupplierOpeningCorrect,
        ReturnTag, ReturnOfSupplier, ReturnPreview, ReturnSave, ReturnTakeBack, ReturnPrint, ReturnGet,
        ReturnList, CreditNote, CreditNoteWithdraw, MoneyBack, MoneyBackCorrect, MoneyBackGet,
    }

    /// <summary>
    /// The endpoint each action calls ("METHOD route template", as ASP.NET Core routes it). Several actions may share an
    /// endpoint (field-level rights). <see cref="Every_endpoint_has_a_rule_in_this_table"/> fails for an endpoint that is
    /// neither here nor in <see cref="NoPermission"/>: a new endpoint must get its row in <see cref="Allowed"/>.
    /// </summary>
    private static readonly Dictionary<Act, string> Endpoints = new()
    {
        [Act.SessionMe] = "GET api/session/me",
        [Act.Lookup] = "POST api/lookup/{id}",
        [Act.LookupResolve] = "POST api/lookup/{id}/resolve",
        [Act.RatesList] = "POST api/rates/list",
        [Act.RatesCurrent] = "GET api/rates/current",
        [Act.RatesGet] = "GET api/rates/{id:long}",
        [Act.RatesHistory] = "POST api/rates/history",
        [Act.RatesAdd] = "POST api/rates/save",
        [Act.RatesAddAllBranches] = "POST api/rates/save",
        [Act.PartiesList] = "POST api/parties/list",
        [Act.PartiesGet] = "GET api/parties/{id:long}",
        [Act.PartiesAdd] = "POST api/parties/save",
        [Act.PartiesAddWithLimits] = "POST api/parties/save",
        [Act.PartiesEdit] = "POST api/parties/save",
        [Act.PartiesEditLimits] = "POST api/parties/save",
        [Act.PartiesDeactivate] = "POST api/parties/save",
        [Act.Void] = "POST api/documents/{docType}/{id:long}/void",
        [Act.UsersList] = "POST api/users/list",
        [Act.UsersGet] = "GET api/users/{id}",
        [Act.UsersSave] = "POST api/users/save",
        [Act.UsersResetPassword] = "POST api/users/{id}/reset-password",
        [Act.BranchesList] = "POST api/branches/list",
        [Act.BranchesGet] = "GET api/branches/{id:long}",
        [Act.BranchesSave] = "POST api/branches/save",
        [Act.AuditHistory] = "POST api/audit/history",
        [Act.StockList] = "POST api/stock/tags/list",
        [Act.StockGet] = "GET api/stock/tags/{id:long}",
        [Act.StockByNo] = "GET api/stock/tags/by-no/{tagNo}",
        [Act.StockSave] = "POST api/stock/tags/save",
        [Act.StockTransfer] = "POST api/stock/tags/{id:long}/transfer",
        [Act.StockRemove] = "POST api/stock/tags/{id:long}/remove",
        [Act.PurityList] = "POST api/purities/list",
        [Act.PurityGet] = "GET api/purities/{id:long}",
        [Act.PuritySave] = "POST api/purities/save",
        [Act.CategoryList] = "POST api/inventory/categories/list",
        [Act.CategoryGet] = "GET api/inventory/categories/{id:long}",
        [Act.CategorySave] = "POST api/inventory/categories/save",
        [Act.StoneTypeList] = "POST api/inventory/stone-types/list",
        [Act.StoneTypeGet] = "GET api/inventory/stone-types/{id:long}",
        [Act.StoneTypeSave] = "POST api/inventory/stone-types/save",
        [Act.SalesGet] = "GET api/sales/invoices/{id:long}",
        [Act.SalesList] = "POST api/sales/invoices/list",
        [Act.SalesDrafts] = "POST api/sales/invoices/drafts/list",
        [Act.SalesCalculate] = "POST api/sales/invoices/calculate",
        [Act.SalesSave] = "POST api/sales/invoices/save",
        [Act.SalesDelete] = "DELETE api/sales/invoices/{id:long}",
        [Act.SalesPost] = "POST api/sales/invoices/{id:long}/post",
        [Act.SalesPrint] = "POST api/sales/invoices/{id:long}/print",
        [Act.SalesVoid] = "POST api/sales/invoices/{id:long}/void",
        [Act.EstimatesList] = "POST api/sales/estimates/list",
        [Act.EstimatesGet] = "GET api/sales/estimates/{id:long}",
        [Act.EstimatesSave] = "POST api/sales/estimates/save",
        [Act.EstimatesPrint] = "GET api/sales/estimates/{id:long}/print",
        [Act.EstimatesForBill] = "GET api/sales/estimates/{id:long}/for-bill",
        [Act.CountOpen] = "GET api/stock/counts/open",
        [Act.CountScan] = "POST api/stock/counts/{id:long}/scans",
        [Act.CountStart] = "POST api/stock/counts/start",
        [Act.CountClose] = "POST api/stock/counts/{id:long}/close",
        [Act.CountCancel] = "POST api/stock/counts/{id:long}/cancel",
        [Act.CountList] = "POST api/stock/counts/list",
        [Act.CountGet] = "GET api/stock/counts/{id:long}",
        [Act.CountPieces] = "POST api/stock/counts/{id:long}/pieces",
        [Act.CashDay] = "GET api/cash/day",
        [Act.CashCount] = "POST api/cash/counts",
        [Act.CashClose] = "POST api/cash/closings",
        [Act.CashMovementAdd] = "POST api/cash/movements",
        [Act.CashMovements] = "POST api/cash/movements/list",
        [Act.CashDays] = "POST api/cash/days/list",
        [Act.CashDayReport] = "GET api/cash/days/{day}",
        [Act.UdhaarBrief] = "GET api/accounts/{partyId:long}/brief",
        [Act.UdhaarAccount] = "GET api/accounts/{partyId:long}",
        [Act.UdhaarOfBill] = "GET api/sales/invoices/{id:long}/on-account",
        [Act.UdhaarOwing] = "POST api/accounts/owing",
        [Act.UdhaarReceive] = "POST api/receipts",
        [Act.UdhaarReceiptGet] = "GET api/receipts/{id:long}",
        [Act.UdhaarReceiptPrint] = "POST api/receipts/{id:long}/print",
        [Act.UdhaarCorrect] = "POST api/receipts/{id:long}/correct",
        [Act.UdhaarPayBack] = "POST api/receipts/pay-back",
        [Act.UdhaarOpening] = "POST api/accounts/{partyId:long}/opening",
        [Act.UdhaarOpeningCorrect] = "POST api/accounts/{partyId:long}/opening/correct",
        [Act.OldGoldWaiting] = "GET api/old-gold/waiting",
        [Act.OldGoldCheck] = "POST api/old-gold/checks",
        [Act.OldGoldReason] = "POST api/old-gold/checks/{id:long}/reason",
        [Act.OldGoldList] = "POST api/old-gold/list",
        [Act.OldGoldGet] = "GET api/old-gold/{id:long}",
        [Act.OldGoldSafe] = "GET api/old-gold/safe",
        [Act.OldGoldSend] = "POST api/old-gold/batches",
        [Act.OldGoldBatches] = "POST api/old-gold/batches/list",
        [Act.OldGoldBatchGet] = "GET api/old-gold/batches/{id:long}",
        [Act.OldGoldResult] = "POST api/old-gold/batches/{id:long}/result",
        [Act.OldGoldUse] = "POST api/old-gold/{id:long}/use",
        [Act.ReturnList] = "POST api/purchases/returns/list",
        [Act.CreditNote] = "POST api/purchases/returns/{id:long}/credit-note",
        [Act.CreditNoteWithdraw] = "POST api/purchases/returns/{id:long}/credit-note/withdraw",
        [Act.MoneyBack] = "POST api/purchases/money-back",
        [Act.MoneyBackCorrect] = "POST api/purchases/money-back/{id:long}/correct",
        [Act.MoneyBackGet] = "GET api/purchases/money-back/{id:long}",
        [Act.ReturnTag] = "POST api/purchases/returns/tag",
        [Act.ReturnOfSupplier] = "GET api/purchases/returns/supplier/{supplierId:long}",
        [Act.ReturnPreview] = "POST api/purchases/returns/preview",
        [Act.ReturnSave] = "POST api/purchases/returns",
        [Act.ReturnTakeBack] = "POST api/purchases/returns/{id:long}/take-back",
        [Act.ReturnPrint] = "POST api/purchases/returns/{id:long}/print",
        [Act.ReturnGet] = "GET api/purchases/returns/{id:long}",
        [Act.PurchaseSetup] = "GET api/purchases/setup",
        [Act.PurchaseSave] = "POST api/purchases",
        [Act.PurchaseList] = "POST api/purchases/list",
        [Act.PurchaseGet] = "GET api/purchases/{id:long}",
        [Act.PurchaseCancel] = "POST api/purchases/{id:long}/cancel",
        [Act.PurchaseLine] = "GET api/purchases/lines/{id:long}",
        [Act.PurchaseLineClose] = "POST api/purchases/lines/{id:long}/close",
        [Act.SupplierAccount] = "GET api/purchases/accounts/{supplierId:long}",
        [Act.SupplierPay] = "POST api/purchases/payments",
        [Act.SupplierCorrect] = "POST api/purchases/payments/{id:long}/correct",
        [Act.SupplierPaymentPrint] = "POST api/purchases/payments/{id:long}/print",
        [Act.SupplierPaymentGet] = "GET api/purchases/payments/{id:long}",
        [Act.SupplierPaymentList] = "POST api/purchases/payments/list",
        [Act.SupplierDue] = "POST api/purchases/due",
        [Act.SupplierOpening] = "POST api/purchases/accounts/{supplierId:long}/opening",
        [Act.SupplierOpeningCorrect] = "POST api/purchases/accounts/{supplierId:long}/opening/correct",
        [Act.ImportSetup] = "GET api/stock/import/setup",
        [Act.ImportCheck] = "POST api/stock/import/check",
        [Act.ImportRun] = "POST api/stock/import",
        [Act.ImportList] = "POST api/stock/import/list",
        [Act.ImportPieces] = "POST api/stock/import/{id:long}/pieces",
        [Act.SummaryDay] = "GET api/summary/day",
        [Act.SummarySettingsGet] = "GET api/summary/settings",
        [Act.SummarySettingsSave] = "POST api/summary/settings",
        [Act.LabelCheck] = "POST api/stock/labels/check",
        [Act.LabelPrint] = "POST api/stock/labels/print",
        [Act.LabelSettingsGet] = "GET api/stock/labels/settings",
        [Act.LabelSettingsSave] = "POST api/stock/labels/settings",
    };

    /// <summary>Endpoints no permission guards, each with the reason. Everything else is in <see cref="Endpoints"/>.</summary>
    private static readonly Dictionary<string, string> NoPermission = new()
    {
        ["GET api/auth/options"] = "before sign-in: the sign-in page's choices",
        ["POST api/auth/login"] = "before sign-in (LoginLockoutTests)",
        ["POST api/auth/refresh"] = "the refresh cookie is the proof (RefreshTokenTests)",
        ["POST api/auth/password"] = "any signed-in user, own password only, current password required",
        ["POST api/auth/password/expired"] = "before sign-in, with the expired password",
        ["POST api/auth/logout"] = "ends the cookie's own session",
        ["GET api/common/messages"] = "UI texts, also for the sign-in page",
        ["POST api/common/client-log"] = "browser errors, also from the sign-in page (ClientLogTests)",
        ["GET api/common/ping"] = "health check",
    };

    private static readonly Act[] ReadOnly =
        [Act.SessionMe, Act.Lookup, Act.LookupResolve, Act.RatesList, Act.RatesCurrent, Act.RatesGet, Act.RatesHistory,
         Act.PartiesList, Act.PartiesGet, Act.StockList, Act.StockGet, Act.StockByNo, Act.PurityList, Act.PurityGet,
         Act.CategoryList, Act.CategoryGet, Act.StoneTypeList, Act.StoneTypeGet,
         Act.SalesGet, Act.SalesList, Act.SalesDrafts, Act.EstimatesList, Act.EstimatesGet];

    /// <summary>Everyone at the counter, but not AUDITOR.</summary>
    private static readonly Act[] Billing = [Act.SalesCalculate, Act.SalesSave, Act.SalesDelete, Act.SalesPost, Act.SalesPrint,
        Act.SalesVoid, Act.EstimatesSave, Act.EstimatesPrint, Act.EstimatesForBill];

    private static readonly Act[] ManagerWrites =
        [Act.RatesAdd, Act.PartiesAdd, Act.PartiesAddWithLimits, Act.PartiesEdit, Act.PartiesEditLimits, Act.PartiesDeactivate,
         Act.StockSave, Act.StockTransfer, Act.StockRemove, Act.CategorySave, Act.StoneTypeSave, .. Billing];

    /// <summary>Day close (D21): counting and entries (a cashier too), and looking at the days (an auditor too).</summary>
    private static readonly Act[] CashCounting = [Act.CashDay, Act.CashCount, Act.CashClose, Act.CashMovementAdd, Act.CashMovements];
    private static readonly Act[] CashLooking = [Act.CashDays, Act.CashDayReport];

    /// <summary>Staff and branches: OWNER and ADMIN (the finer user rules are in UserAdminTests).</summary>
    private static readonly Act[] Admin = [Act.UsersSave, Act.UsersResetPassword, Act.BranchesList, Act.BranchesGet, Act.BranchesSave];

    /// <summary>Stock counts (D20): a cashier scans, only these start and end one, and an auditor looks.</summary>
    private static readonly Act[] CountScanning = [Act.CountOpen, Act.CountScan];
    private static readonly Act[] CountLooking = [Act.CountList, Act.CountGet, Act.CountPieces];
    private static readonly Act[] CountManaging = [.. CountScanning, Act.CountStart, Act.CountClose, Act.CountCancel, .. CountLooking];

    /// <summary>Stock import (D25): the owner and the admin, nobody else.</summary>
    private static readonly Act[] Importing = [Act.ImportSetup, Act.ImportCheck, Act.ImportRun, Act.ImportList, Act.ImportPieces];

    /// <summary>Tag labels (D26): who may add a tag may print its label.</summary>
    private static readonly Act[] Labelling = [Act.LabelCheck, Act.LabelPrint, Act.LabelSettingsGet, Act.LabelSettingsSave];

    /// <summary>Evening summary (D23): OWNER and ADMIN read it, only the OWNER changes its settings.</summary>
    private static readonly Act[] SummarySetting = [Act.SummarySettingsGet, Act.SummarySettingsSave];

    /// <summary>Customers' accounts (D24): the counter sees one customer and takes money, the list of all who owe is not for it.</summary>
    private static readonly Act[] UdhaarLooking = [Act.UdhaarBrief, Act.UdhaarAccount, Act.UdhaarReceiptGet, Act.UdhaarOfBill];
    private static readonly Act[] UdhaarManaging = [.. UdhaarLooking, Act.UdhaarReceive, Act.UdhaarReceiptPrint, Act.UdhaarOwing, Act.UdhaarCorrect, Act.UdhaarPayBack];
    private static readonly Act[] UdhaarAll = [.. UdhaarManaging, Act.UdhaarOpening, Act.UdhaarOpeningCorrect];

    /// <summary>Old gold (D22): everyone who bills weighs, blind; the book tells what was noticed, so it is not for a cashier.</summary>
    private static readonly Act[] OldGoldWeighing = [Act.OldGoldWaiting, Act.OldGoldCheck, Act.OldGoldReason];
    private static readonly Act[] OldGoldLooking = [Act.OldGoldList, Act.OldGoldGet, Act.OldGoldBatches, Act.OldGoldBatchGet];
    /// <summary>Out of the safe (step 2): whoever runs the shop, never a cashier.</summary>
    private static readonly Act[] OldGoldSending = [Act.OldGoldSafe, Act.OldGoldSend, Act.OldGoldResult, Act.OldGoldUse];

    /// <summary>Purchases (D27) show cost prices: nothing of them for a cashier.</summary>
    private static readonly Act[] PurchaseLooking = [Act.PurchaseList, Act.PurchaseGet, Act.SupplierAccount, Act.SupplierPaymentGet, Act.SupplierPaymentList, Act.SupplierDue, Act.ReturnGet, Act.ReturnList, Act.MoneyBackGet];
    private static readonly Act[] PurchaseAll = [.. PurchaseLooking, Act.PurchaseSetup, Act.PurchaseSave, Act.PurchaseCancel, Act.PurchaseLine, Act.PurchaseLineClose,
        Act.ReturnTag, Act.ReturnOfSupplier, Act.ReturnPreview, Act.ReturnSave, Act.ReturnTakeBack, Act.ReturnPrint,
        Act.CreditNote, Act.CreditNoteWithdraw, Act.MoneyBack, Act.MoneyBackCorrect,
        Act.SupplierPay, Act.SupplierCorrect, Act.SupplierPaymentPrint];
    /// <summary>What was owed before CaratFlow: never the manager who pays (D27).</summary>
    private static readonly Act[] SupplierOpenings = [Act.SupplierOpening, Act.SupplierOpeningCorrect];

    /// <summary>Read-only user endpoints; saves and resets per role are in UserAdminTests.</summary>
    private static readonly Act[] UsersRead = [Act.UsersList, Act.UsersGet];

    /// <summary>The approved table.</summary>
    private static readonly Dictionary<string, Act[]> Allowed = new()
    {
        [RoleLogins.Owner] = [.. ReadOnly, .. ManagerWrites, Act.RatesAddAllBranches, Act.Void, .. UsersRead, .. Admin, Act.AuditHistory, Act.PuritySave,
            .. CountManaging, .. CashCounting, .. CashLooking, .. Importing, .. Labelling, Act.SummaryDay, .. SummarySetting, .. UdhaarAll,
            .. OldGoldWeighing, .. OldGoldLooking, .. OldGoldSending, .. PurchaseAll, .. SupplierOpenings],
        [RoleLogins.Admin] = [.. ReadOnly, .. ManagerWrites, Act.RatesAddAllBranches, .. UsersRead, .. Admin, Act.AuditHistory, Act.PuritySave,
            .. CountManaging, .. CashCounting, .. CashLooking, .. Importing, .. Labelling, Act.SummaryDay, .. UdhaarAll, .. OldGoldWeighing, .. OldGoldLooking,
            .. OldGoldSending, .. PurchaseAll, .. SupplierOpenings],
        [RoleLogins.Manager] = [.. ReadOnly, .. ManagerWrites, .. CountManaging, .. CashCounting, .. CashLooking, .. Labelling, .. UdhaarManaging,
            .. OldGoldWeighing, .. OldGoldLooking, .. OldGoldSending, .. PurchaseAll],
        [RoleLogins.Cashier] = [.. ReadOnly, Act.PartiesAdd, Act.PartiesEdit, .. Billing, .. CountScanning, .. CashCounting,
            .. UdhaarLooking, Act.UdhaarReceive, Act.UdhaarReceiptPrint, .. OldGoldWeighing],
        [RoleLogins.Auditor] = [.. ReadOnly, Act.AuditHistory, .. CountLooking, .. CashLooking, .. UdhaarLooking, Act.UdhaarOwing, .. OldGoldLooking, .. PurchaseLooking],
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
                Act.CountScan or Act.CountClose or Act.CountCancel or Act.CountGet or Act.CountPieces or Act.ImportPieces => HttpStatusCode.NotFound,
                // No receipt or bill has id 0; the others are empty and refused by their checks. All after the permission.
                Act.UdhaarReceiptGet or Act.UdhaarCorrect or Act.UdhaarOfBill or Act.UdhaarReceiptPrint => HttpStatusCode.NotFound,
                Act.UdhaarReceive or Act.UdhaarPayBack or Act.UdhaarOpening or Act.UdhaarOpeningCorrect => HttpStatusCode.UnprocessableEntity,
                // No packet has id 0; an empty weighing or reason is refused by its checks.
                Act.OldGoldGet or Act.OldGoldBatchGet or Act.PurchaseGet or Act.PurchaseLine or Act.SupplierAccount
                    or Act.SupplierPaymentGet or Act.SupplierPaymentPrint or Act.ReturnOfSupplier or Act.ReturnPrint or Act.ReturnGet or Act.CreditNote or Act.MoneyBackGet => HttpStatusCode.NotFound,
                Act.PurchaseSave or Act.PurchaseCancel or Act.PurchaseLineClose or Act.SupplierPay or Act.SupplierCorrect or Act.SupplierOpening
                    or Act.SupplierOpeningCorrect or Act.ReturnTag or Act.ReturnPreview or Act.ReturnSave or Act.ReturnTakeBack
                    or Act.CreditNoteWithdraw or Act.MoneyBack or Act.MoneyBackCorrect => HttpStatusCode.UnprocessableEntity,
                Act.OldGoldCheck or Act.OldGoldReason or Act.OldGoldSend or Act.OldGoldResult or Act.OldGoldUse => HttpStatusCode.UnprocessableEntity,
                Act.SalesPost or Act.ImportRun => HttpStatusCode.Conflict, // ImportRun: an empty file, never checked
                Act.EstimatesSave or Act.CountStart => HttpStatusCode.UnprocessableEntity,
                // Row 0 / a name that does not exist: looked up after the permission.
                Act.PurityGet or Act.CategoryGet or Act.StoneTypeGet or Act.StockByNo or Act.StockTransfer or Act.SalesPrint
                    or Act.SalesVoid or Act.UsersResetPassword or Act.BranchesGet or Act.CashDayReport => HttpStatusCode.NotFound,
                // An empty body, or a day long past: refused by the checks after the permission; nothing written.
                Act.UsersSave or Act.BranchesSave or Act.CashCount or Act.CashClose or Act.CashMovementAdd or Act.CashDay
                    or Act.LabelPrint or Act.LabelSettingsSave or Act.SummarySettingsSave
                    => HttpStatusCode.UnprocessableEntity,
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

    /// <summary>
    /// Every endpoint the API maps (read from ASP.NET Core's routing, so nothing can be forgotten) has a rule here: an
    /// action in <see cref="Endpoints"/>, whose row in <see cref="Allowed"/> the theory above checks for every role, or a
    /// reason in <see cref="NoPermission"/>. And nothing listed here is gone from the API.
    /// </summary>
    [Fact]
    public void Every_endpoint_has_a_rule_in_this_table()
    {
        // EndpointDataSource: the routing system's own list of every mapped endpoint (all controllers' actions).
        var mapped = db.App.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["ANY"])
                .Select(m => $"{m} {e.RoutePattern.RawText?.TrimStart('/')}"))
            .ToHashSet(StringComparer.Ordinal);
        var listed = Endpoints.Values.Concat(NoPermission.Keys).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(mapped.Except(listed).Order()); // a new endpoint: give it an Act and a row in Allowed
        Assert.Empty(listed.Except(mapped).Order()); // listed but no longer in the API
        Assert.Empty(Enum.GetValues<Act>().Where(a => !Endpoints.ContainsKey(a)));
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
            // Each of these is refused by its own checks after the permission (no row 0, an empty body), so nothing is
            // written and other tests on the same database are not disturbed.
            Act.RatesCurrent => _http.SendJsonAsync("/api/rates/current", null, token, HttpMethod.Get),
            Act.LookupResolve => _http.SendJsonAsync("/api/lookup/party.any/resolve", new { text = "Role" }, token),
            Act.PurityGet => _http.SendJsonAsync("/api/purities/0", null, token, HttpMethod.Get),
            Act.CategoryList => _http.SendJsonAsync("/api/inventory/categories/list", new { }, token),
            Act.CategoryGet => _http.SendJsonAsync("/api/inventory/categories/0", null, token, HttpMethod.Get),
            Act.StoneTypeList => _http.SendJsonAsync("/api/inventory/stone-types/list", new { }, token),
            Act.StoneTypeGet => _http.SendJsonAsync("/api/inventory/stone-types/0", null, token, HttpMethod.Get),
            Act.StockByNo => _http.SendJsonAsync("/api/stock/tags/by-no/NO-SUCH-TAG", null, token, HttpMethod.Get),
            Act.StockTransfer => _http.SendJsonAsync("/api/stock/tags/0/transfer", new { rowVersion = 1, toBranchId = Client.OtherBranchId }, token),
            Act.SalesList => _http.SendJsonAsync("/api/sales/invoices/list", new { }, token),
            Act.SalesPrint => _http.SendJsonAsync("/api/sales/invoices/0/print", new { }, token),
            Act.SalesVoid => _http.SendJsonAsync("/api/sales/invoices/0/void", new { reason = "test", rowVersion = 1 }, token),
            Act.UsersSave => _http.SendJsonAsync("/api/users/save", Add(new { }), token),
            Act.UsersResetPassword => _http.SendJsonAsync("/api/users/no-such-user/reset-password", new { }, token),
            Act.BranchesList => _http.SendJsonAsync("/api/branches/list", new { }, token),
            Act.BranchesGet => _http.SendJsonAsync("/api/branches/0", null, token, HttpMethod.Get),
            Act.BranchesSave => _http.SendJsonAsync("/api/branches/save", Add(new { }), token),
            Act.OldGoldWaiting => _http.SendJsonAsync("/api/old-gold/waiting", null, token, HttpMethod.Get),
            Act.OldGoldCheck => _http.SendJsonAsync("/api/old-gold/checks", new { }, token),
            Act.OldGoldReason => _http.SendJsonAsync("/api/old-gold/checks/0/reason", new { }, token),
            Act.OldGoldList => _http.SendJsonAsync("/api/old-gold/list", new { }, token),
            Act.OldGoldGet => _http.SendJsonAsync("/api/old-gold/0", null, token, HttpMethod.Get),
            Act.OldGoldSafe => _http.SendJsonAsync("/api/old-gold/safe", null, token, HttpMethod.Get),
            Act.OldGoldSend => _http.SendJsonAsync("/api/old-gold/batches", new { }, token),
            Act.OldGoldBatches => _http.SendJsonAsync("/api/old-gold/batches/list", new { }, token),
            Act.OldGoldBatchGet => _http.SendJsonAsync("/api/old-gold/batches/0", null, token, HttpMethod.Get),
            Act.OldGoldResult => _http.SendJsonAsync("/api/old-gold/batches/0/result", new { }, token),
            Act.OldGoldUse => _http.SendJsonAsync("/api/old-gold/0/use", new { }, token),
            Act.ReturnList => _http.SendJsonAsync("/api/purchases/returns/list", new { }, token),
            Act.CreditNote => _http.SendJsonAsync("/api/purchases/returns/0/credit-note", new { }, token),
            Act.CreditNoteWithdraw => _http.SendJsonAsync("/api/purchases/returns/0/credit-note/withdraw", new { }, token),
            Act.MoneyBack => _http.SendJsonAsync("/api/purchases/money-back", new { }, token),
            Act.MoneyBackCorrect => _http.SendJsonAsync("/api/purchases/money-back/0/correct", new { }, token),
            Act.MoneyBackGet => _http.SendJsonAsync("/api/purchases/money-back/0", null, token, HttpMethod.Get),
            Act.ReturnTag => _http.SendJsonAsync("/api/purchases/returns/tag", new { }, token),
            Act.ReturnOfSupplier => _http.SendJsonAsync("/api/purchases/returns/supplier/0", null, token, HttpMethod.Get),
            Act.ReturnPreview => _http.SendJsonAsync("/api/purchases/returns/preview", new { }, token),
            Act.ReturnSave => _http.SendJsonAsync("/api/purchases/returns", new { }, token),
            Act.ReturnTakeBack => _http.SendJsonAsync("/api/purchases/returns/0/take-back", new { }, token),
            Act.ReturnPrint => _http.SendJsonAsync("/api/purchases/returns/0/print", null, token),
            Act.ReturnGet => _http.SendJsonAsync("/api/purchases/returns/0", null, token, HttpMethod.Get),
            Act.PurchaseSetup => _http.SendJsonAsync("/api/purchases/setup", null, token, HttpMethod.Get),
            Act.PurchaseSave => _http.SendJsonAsync("/api/purchases", new { }, token),
            Act.PurchaseList => _http.SendJsonAsync("/api/purchases/list", new { }, token),
            Act.PurchaseGet => _http.SendJsonAsync("/api/purchases/0", null, token, HttpMethod.Get),
            Act.PurchaseCancel => _http.SendJsonAsync("/api/purchases/0/cancel", new { }, token),
            Act.PurchaseLine => _http.SendJsonAsync("/api/purchases/lines/0", null, token, HttpMethod.Get),
            Act.PurchaseLineClose => _http.SendJsonAsync("/api/purchases/lines/0/close", new { }, token),
            Act.SupplierAccount => _http.SendJsonAsync("/api/purchases/accounts/0", null, token, HttpMethod.Get),
            Act.SupplierPay => _http.SendJsonAsync("/api/purchases/payments", new { }, token),
            Act.SupplierCorrect => _http.SendJsonAsync("/api/purchases/payments/0/correct", new { }, token),
            Act.SupplierPaymentPrint => _http.SendJsonAsync("/api/purchases/payments/0/print", null, token),
            Act.SupplierPaymentGet => _http.SendJsonAsync("/api/purchases/payments/0", null, token, HttpMethod.Get),
            Act.SupplierPaymentList => _http.SendJsonAsync("/api/purchases/payments/list", new { }, token),
            Act.SupplierDue => _http.SendJsonAsync("/api/purchases/due", new { }, token),
            Act.SupplierOpening => _http.SendJsonAsync("/api/purchases/accounts/0/opening", new { }, token),
            Act.SupplierOpeningCorrect => _http.SendJsonAsync("/api/purchases/accounts/0/opening/correct", new { }, token),
            Act.CashDay => _http.SendJsonAsync("/api/cash/day?day=2001-01-01", null, token, HttpMethod.Get),
            Act.CashCount => _http.SendJsonAsync("/api/cash/counts", new { }, token),
            Act.CashClose => _http.SendJsonAsync("/api/cash/closings", new { }, token),
            Act.CashMovementAdd => _http.SendJsonAsync("/api/cash/movements", new { }, token),
            Act.CashMovements => _http.SendJsonAsync("/api/cash/movements/list", new { day = "2001-01-01" }, token),
            Act.CashDays => _http.SendJsonAsync("/api/cash/days/list", new { }, token),
            Act.CashDayReport => _http.SendJsonAsync("/api/cash/days/2001-01-01", null, token, HttpMethod.Get),
            Act.ImportSetup => _http.SendJsonAsync("/api/stock/import/setup", null, token, HttpMethod.Get),
            Act.ImportCheck => _http.SendJsonAsync("/api/stock/import/check", null, token),
            Act.ImportRun => _http.SendJsonAsync($"/api/stock/import?key={Guid.NewGuid()}", null, token),
            Act.ImportList => _http.SendJsonAsync("/api/stock/import/list", new { }, token),
            Act.ImportPieces => _http.SendJsonAsync("/api/stock/import/0/pieces", new { }, token),
            Act.SummaryDay => _http.SendJsonAsync("/api/summary/day", null, token, HttpMethod.Get),
            Act.SummarySettingsGet => _http.SendJsonAsync("/api/summary/settings", null, token, HttpMethod.Get),
            Act.SummarySettingsSave => _http.SendJsonAsync("/api/summary/settings", new { }, token),
            Act.LabelCheck => _http.SendJsonAsync("/api/stock/labels/check", new { }, token),
            Act.LabelPrint => _http.SendJsonAsync("/api/stock/labels/print", new { }, token),
            Act.LabelSettingsGet => _http.SendJsonAsync("/api/stock/labels/settings", null, token, HttpMethod.Get),
            Act.LabelSettingsSave => _http.SendJsonAsync("/api/stock/labels/settings", new { }, token),
            Act.UdhaarBrief => _http.SendJsonAsync($"/api/accounts/{_party}/brief", null, token, HttpMethod.Get),
            Act.UdhaarAccount => _http.SendJsonAsync($"/api/accounts/{_party}", null, token, HttpMethod.Get),
            Act.UdhaarOfBill => _http.SendJsonAsync("/api/sales/invoices/0/on-account", null, token, HttpMethod.Get),
            Act.UdhaarOwing => _http.SendJsonAsync("/api/accounts/owing", new { }, token),
            Act.UdhaarReceive => _http.SendJsonAsync("/api/receipts", new { }, token),
            Act.UdhaarReceiptGet => _http.SendJsonAsync("/api/receipts/0", null, token, HttpMethod.Get),
            Act.UdhaarReceiptPrint => _http.SendJsonAsync("/api/receipts/0/print", new { }, token),
            Act.UdhaarCorrect => _http.SendJsonAsync("/api/receipts/0/correct", new { receiptKey = Guid.NewGuid(), note = "test" }, token),
            Act.UdhaarPayBack => _http.SendJsonAsync("/api/receipts/pay-back", new { }, token),
            Act.UdhaarOpening => _http.SendJsonAsync($"/api/accounts/{_party}/opening", new { }, token),
            Act.UdhaarOpeningCorrect => _http.SendJsonAsync($"/api/accounts/{_party}/opening/correct", new { }, token),
            _ => throw new ArgumentOutOfRangeException(nameof(act)),
        };
    }
}
