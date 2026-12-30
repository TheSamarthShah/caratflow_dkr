using System.Collections.Frozen;
using CaratFlow.Api.Common.Constants;

namespace CaratFlow.Api.Common.Security;

/// <summary>
/// What a signed-in user may do. Endpoints ask for a permission (<see cref="RequirePermissionAttribute"/>),
/// never for a role, so the role → permission table below is the ONE place that decides who does what.
/// The names travel to the UI (login / refresh / session/me), which hides what is not allowed.
/// </summary>
public static class Permissions
{
    public const string RatesView = "rates.view";
    public const string RatesAdd = "rates.add";
    /// <summary>Add a rate for every branch (<c>branch_id</c> NULL, D12), not just the signed-in branch.</summary>
    public const string RatesAddAllBranches = "rates.addAllBranches";

    public const string PartiesView = "parties.view";
    public const string PartiesEdit = "parties.edit";
    /// <summary>Set or change a party's credit limit (₹) or metal limit (g).</summary>
    public const string PartiesEditLimits = "parties.editLimits";
    /// <summary>Change a party's <c>is_active</c>: a deactivated customer disappears from billing.</summary>
    public const string PartiesDeactivate = "parties.deactivate";

    /// <summary>Void a posted document (D6). The void transaction checks the OWNER role again in the database.</summary>
    public const string DocumentsVoid = "documents.void";

    /// <summary>
    /// Staff users: list, add, edit (name, role, home branch, active) and reset passwords (D14). The user service
    /// adds rules no permission can express: only an OWNER touches an OWNER, never the last active OWNER, never
    /// one's own role or active flag.
    /// </summary>
    public const string UsersManage = "users.manage";

    /// <summary>
    /// Branches: list, add, edit (legal name, address, GSTIN, invoice prefix, active). What goes on every tax invoice, so
    /// OWNER and ADMIN only. The state stays with the CLI once the branch exists (D18).
    /// </summary>
    public const string BranchesManage = "branches.manage";

    /// <summary>Read the change history report (D15): who changed which master value, from what to what.</summary>
    public const string AuditView = "audit.view";

    /// <summary>See tags, their stones, HUIDs and movements, and the stock list. Everyone.</summary>
    public const string StockView = "stock.view";
    /// <summary>Add a tag and edit an IN_STOCK tag (a SOLD or REMOVED tag is never edited).</summary>
    public const string StockEdit = "stock.edit";
    /// <summary>Remove a tag from stock (with a reason) or transfer it to another branch.</summary>
    public const string StockMove = "stock.move";
    /// <summary>See a tag's cost. Without it the API leaves cost out of every answer and keeps the stored value.</summary>
    public const string StockViewCost = "stock.viewCost";
    /// <summary>Add / edit item categories and stone types.</summary>
    public const string InventoryMasters = "inventory.masters";
    /// <summary>Add / edit metal purities. A wrong touch changes every fine weight, so only OWNER and ADMIN.</summary>
    public const string PuritiesEdit = "purities.edit";

    /// <summary>Scan pieces into the branch's open stock count (D20). It never shows what is expected or missing.</summary>
    public const string StockCount = "stock.count";
    /// <summary>Start, close and cancel a stock count, and see what is missing while it is open (D20).</summary>
    public const string StockCountManage = "stock.countManage";
    /// <summary>List stock counts and open a stored result (D20). Not CASHIER: a result tells what was noticed.</summary>
    public const string StockCountView = "stock.countView";

    /// <summary>Open a sales bill and list the branch's held drafts. Everyone.</summary>
    public const string SalesView = "sales.view";
    /// <summary>Price a bill, hold it as a draft, delete a draft and post it.</summary>
    public const string SalesBill = "sales.bill";
    /// <summary>
    /// Void a POSTED bill of this branch (D6, D18 "Void"): its pieces go back to stock and the refunds are recorded. Its own
    /// permission, so a shop can narrow it later. The database allows OWNER, ADMIN, MANAGER and CASHIER (migration 116):
    /// this list may shrink, never grow past that.
    /// </summary>
    public const string SalesVoid = "sales.void";

    /// <summary>
    /// Day close (D21): count the drawer and close the day, record opening money, money added, expenses and "other", and
    /// correct them. The count is blind: the expected amount comes only in the answer to a count.
    /// </summary>
    public const string CashCount = "cash.count";
    /// <summary>See every day with its counts, differences and entries, print it; and the bills list's cash sums of days
    /// that are not closed yet (D21).</summary>
    public const string CashView = "cash.view";
    /// <summary>Money taken to the bank or by the owner, also at a closing (D21). The database checks the role too.</summary>
    public const string CashTakeOut = "cash.takeOut";

    /// <summary>Read the evening summaries of the signed-in branch (D23): OWNER, ADMIN.</summary>
    public const string SummaryView = "summary.view";
    /// <summary>The summary's time, discount limit, sending and the owner's phone (D23): OWNER. The database checks the role too.</summary>
    public const string SummarySettings = "summary.settings";

    /// <summary>Import the shop's stock from a CSV file, and see past imports (D25): OWNER, ADMIN.</summary>
    public const string StockImport = "stock.import";
    /// <summary>See ONE customer's account, balance and limit (D24): everyone at the counter, and AUDITOR.</summary>
    public const string UdhaarView = "udhaar.view";
    /// <summary>The list of ALL who owe, with phone numbers (D24). Not CASHIER: it is the shop's customer list with their debts.</summary>
    public const string UdhaarList = "udhaar.list";
    /// <summary>Post a bill whose rest goes on the customer's account, up to their limit (D24).</summary>
    public const string UdhaarGive = "udhaar.give";
    /// <summary>Take money from a customer and give a receipt (D24).</summary>
    public const string UdhaarReceive = "udhaar.receive";
    /// <summary>Correct a receipt and pay a customer's credit back (D24): OWNER, ADMIN, MANAGER. The database checks the role too.</summary>
    public const string UdhaarCorrect = "udhaar.correct";
    /// <summary>Enter what a customer owed before CaratFlow (D24): OWNER, ADMIN. The database checks the role too.</summary>
    public const string UdhaarOpening = "udhaar.opening";

    /// <summary>Weigh a packet of old gold somebody else took in (D22), blind. Everyone who bills; the database refuses one's own packet.</summary>
    public const string OldGoldCheck = "oldGold.check";
    /// <summary>The old gold book: figures, differences, who took what (D22). Not CASHIER: it tells what was noticed.</summary>
    public const string OldGoldView = "oldGold.view";
    /// <summary>Send packets out, record what came back, take a packet out of the safe (D22): OWNER, ADMIN, MANAGER. The database checks the role too.</summary>
    public const string OldGoldSend = "oldGold.send";
    /// <summary>Enter and cancel suppliers' bills, close a line, tag from a bill (D27): OWNER, ADMIN, MANAGER. The database checks the role too.</summary>
    public const string PurchaseEdit = "purchase.edit";
    /// <summary>Suppliers' bills and accounts (D27). Not CASHIER: they show cost prices.</summary>
    public const string PurchaseView = "purchase.view";
    /// <summary>Pay a supplier, take a payment back, print the voucher (D27): OWNER, ADMIN, MANAGER. The database checks the role too.</summary>
    public const string PurchasePay = "purchase.pay";
    /// <summary>Send goods back to a supplier, take that back, enter their credit note (D27): OWNER, ADMIN, MANAGER. The database checks the role too.</summary>
    public const string PurchaseReturn = "purchase.return";
    /// <summary>What the shop owed a supplier before CaratFlow (D27): OWNER, ADMIN. The database checks the role too.</summary>
    public const string PurchaseOpening = "purchase.opening";
}

/// <summary>
/// Role → permissions. Kept in code (not the database) so every change goes through review.
/// An unknown role (the column default <c>STAFF</c>, a typo) gets <see cref="ReadOnly"/>: failing closed.
/// AUDITOR is read-only everywhere and may read the change history.
/// </summary>
public static class RolePermissions
{
    private static readonly string[] ReadOnly = [Permissions.RatesView, Permissions.PartiesView, Permissions.StockView, Permissions.SalesView];

    /// <summary>Stock work of OWNER, ADMIN and MANAGER.</summary>
    private static readonly string[] StockWork =
        [Permissions.StockEdit, Permissions.StockMove, Permissions.StockViewCost, Permissions.InventoryMasters,
         Permissions.StockCount, Permissions.StockCountManage, Permissions.StockCountView];

    /// <summary>Day close of OWNER, ADMIN and MANAGER (D21). A CASHIER only counts; an AUDITOR only looks.</summary>
    private static readonly string[] CashWork = [Permissions.CashCount, Permissions.CashView, Permissions.CashTakeOut];

    /// <summary>Customers' accounts (D24): at the counter, and what a MANAGER may do on top.</summary>
    private static readonly string[] UdhaarCounter = [Permissions.UdhaarView, Permissions.UdhaarGive, Permissions.UdhaarReceive];
    private static readonly string[] UdhaarWork = [.. UdhaarCounter, Permissions.UdhaarList, Permissions.UdhaarCorrect];

    /// <summary>Old gold book of OWNER, ADMIN and MANAGER (D22). A CASHIER only weighs; an AUDITOR only looks.</summary>
    private static readonly string[] OldGoldWork = [Permissions.OldGoldCheck, Permissions.OldGoldView, Permissions.OldGoldSend];

    /// <summary>Purchases of OWNER, ADMIN and MANAGER (D27). An AUDITOR only looks.</summary>
    private static readonly string[] PurchaseWork = [Permissions.PurchaseEdit, Permissions.PurchaseView, Permissions.PurchasePay, Permissions.PurchaseReturn];

    // FrozenDictionary / FrozenSet (.NET 8+): immutable collections optimised for many reads after one build.
    private static readonly FrozenDictionary<string, FrozenSet<string>> Map = new Dictionary<string, string[]>
    {
        [Roles.Owner] =
        [
            .. ReadOnly, Permissions.RatesAdd, Permissions.RatesAddAllBranches,
            Permissions.PartiesEdit, Permissions.PartiesEditLimits, Permissions.PartiesDeactivate,
            Permissions.DocumentsVoid, Permissions.UsersManage, Permissions.BranchesManage, Permissions.AuditView,
            Permissions.SummaryView, Permissions.SummarySettings,
            Permissions.StockImport,
            .. StockWork, Permissions.PuritiesEdit, Permissions.SalesBill, Permissions.SalesVoid, .. CashWork,
            .. UdhaarWork, Permissions.UdhaarOpening, .. OldGoldWork, .. PurchaseWork, Permissions.PurchaseOpening,
        ],
        [Roles.Admin] =
        [
            .. ReadOnly, Permissions.RatesAdd, Permissions.RatesAddAllBranches,
            Permissions.PartiesEdit, Permissions.PartiesEditLimits, Permissions.PartiesDeactivate,
            Permissions.UsersManage, Permissions.BranchesManage, Permissions.AuditView, Permissions.SummaryView,
            Permissions.StockImport,
            .. StockWork, Permissions.PuritiesEdit, Permissions.SalesBill, Permissions.SalesVoid, .. CashWork,
            .. UdhaarWork, Permissions.UdhaarOpening, .. OldGoldWork, .. PurchaseWork, Permissions.PurchaseOpening,
        ],
        [Roles.Manager] =
        [
            .. ReadOnly, Permissions.RatesAdd,
            Permissions.PartiesEdit, Permissions.PartiesEditLimits, Permissions.PartiesDeactivate,
            .. StockWork, Permissions.SalesBill, Permissions.SalesVoid, .. CashWork, .. UdhaarWork, .. OldGoldWork, .. PurchaseWork,
        ],
        [Roles.Cashier] = [.. ReadOnly, Permissions.PartiesEdit, Permissions.SalesBill, Permissions.SalesVoid, Permissions.StockCount, Permissions.CashCount,
            .. UdhaarCounter, Permissions.OldGoldCheck],
        [Roles.Auditor] = [.. ReadOnly, Permissions.AuditView, Permissions.StockViewCost, Permissions.StockCountView, Permissions.CashView,
            Permissions.UdhaarView, Permissions.UdhaarList, Permissions.OldGoldView, Permissions.PurchaseView],
    }.ToFrozenDictionary(kv => kv.Key, kv => kv.Value.ToFrozenSet(StringComparer.Ordinal), StringComparer.Ordinal);

    private static readonly FrozenSet<string> ReadOnlySet = ReadOnly.ToFrozenSet(StringComparer.Ordinal);

    public static FrozenSet<string> For(string? role) =>
        Map.TryGetValue(role?.Trim().ToUpperInvariant() ?? "", out var permissions) ? permissions : ReadOnlySet;
}
