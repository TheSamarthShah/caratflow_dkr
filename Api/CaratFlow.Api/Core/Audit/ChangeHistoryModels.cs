using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Core.Audit;

/// <summary>
/// Change history filters (D15). Dates are Indian calendar days, both inclusive; blank "to" = today, blank "from"
/// = 30 days before "to". <c>TableName</c> must be one of <see cref="ChangeHistoryTables.All"/>.
/// </summary>
public sealed record ChangeHistoryRequest(
    string? TableName,
    string? RowKey,
    string? UserId,
    DateOnly? FromDate,
    DateOnly? ToDate,
    GridQueryRequest? Query);

/// <summary>
/// One report line. An UPDATE is one line per changed column; an INSERT ("Created") and a DELETE are one line
/// each, their values stay in audit.row_change. <c>Action</c> is one of <see cref="ChangeHistoryActions"/>.
/// <c>OldValue</c> / <c>NewValue</c> are null for hidden columns and password changes: their values are never stored.
/// </summary>
public sealed record ChangeHistoryRow(
    string LineId,
    long ChangeId,
    DateTimeOffset ChangedAt,
    string? UserId,
    string? UserName,
    string? BranchName,
    string TableName,
    string RowKey,
    string Action,
    string? ColumnName,
    string? OldValue,
    string? NewValue,
    string DbRole,
    long TxId);

/// <summary>What one report line says happened. The UI shows each as a text ("Created", "Password changed or reset").</summary>
public static class ChangeHistoryActions
{
    public const string Created = "CREATED";
    public const string Changed = "CHANGED";
    public const string Deleted = "DELETED";
    /// <summary>A hidden column (PAN, a password hash) changed; only that it changed is stored.</summary>
    public const string HiddenChanged = "HIDDEN";
    /// <summary><c>core.users.tokens_valid_after</c> moved: a password change or reset (S2).</summary>
    public const string Password = "PASSWORD";
}

/// <summary>
/// The tables migration 109 attached history to. The report's table filter accepts only these (a test checks
/// this list against the triggers in the database, so the two can't drift apart).
/// </summary>
public static class ChangeHistoryTables
{
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        "core.branches", "core.users", "core.parties", "core.metal_purities", "core.units", "core.tax_rules",
        "core.system_settings",
        // Migration 110 (stock). Not inventory.stock_movement: append-only, it is its own history.
        "inventory.item_category", "inventory.stone_type", "inventory.tag", "inventory.tag_stone", "inventory.tag_huid",
        // Migration 112 (sales). Not sales.invoice_number_series: a counter, like tag_number_series.
        "sales.invoice", "sales.invoice_line", "sales.invoice_old_gold", "sales.invoice_payment",
        // Migration 116 (void). Append-only, but attached so the owner sees the refunds next to the void.
        "sales.invoice_refund",
        // Migration 119 (stock counts): the count itself. Its scans, start list and result are append-only.
        "inventory.stock_count",
        // Migration 120 (day close, D21). Append-only, attached so the owner sees them in the same report.
        "cash.movement", "cash.count", "cash.closing",
        // Migration 123 (day summary, D23): its settings; the owner's phone only as "changed".
        "summary.setting",
        // Migration 124 (udhaar, D24). Append-only, attached so the owner sees them in the same report.
        "ledger.account_entry", "ledger.receipt", "ledger.receipt_bill",
        // Migration 126 (tag labels, D26): the label's size. The prints are append-only, their own history.
        "inventory.tag_label_setting",
    };
}
