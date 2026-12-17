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
}

/// <summary>
/// Role → permissions. Kept in code (not the database) so every change goes through review.
/// An unknown role (the column default <c>STAFF</c>, a typo) gets <see cref="ReadOnly"/>: failing closed.
/// AUDITOR is read-only everywhere.
/// </summary>
public static class RolePermissions
{
    private static readonly string[] ReadOnly = [Permissions.RatesView, Permissions.PartiesView];

    // FrozenDictionary / FrozenSet (.NET 8+): immutable collections optimised for many reads after one build.
    private static readonly FrozenDictionary<string, FrozenSet<string>> Map = new Dictionary<string, string[]>
    {
        [Roles.Owner] =
        [
            .. ReadOnly, Permissions.RatesAdd, Permissions.RatesAddAllBranches,
            Permissions.PartiesEdit, Permissions.PartiesEditLimits, Permissions.PartiesDeactivate,
            Permissions.DocumentsVoid,
        ],
        [Roles.Admin] =
        [
            .. ReadOnly, Permissions.RatesAdd, Permissions.RatesAddAllBranches,
            Permissions.PartiesEdit, Permissions.PartiesEditLimits, Permissions.PartiesDeactivate,
        ],
        [Roles.Manager] =
        [
            .. ReadOnly, Permissions.RatesAdd,
            Permissions.PartiesEdit, Permissions.PartiesEditLimits, Permissions.PartiesDeactivate,
        ],
        [Roles.Cashier] = [.. ReadOnly, Permissions.PartiesEdit],
        [Roles.Auditor] = ReadOnly,
    }.ToFrozenDictionary(kv => kv.Key, kv => kv.Value.ToFrozenSet(StringComparer.Ordinal), StringComparer.Ordinal);

    private static readonly FrozenSet<string> ReadOnlySet = ReadOnly.ToFrozenSet(StringComparer.Ordinal);

    public static FrozenSet<string> For(string? role) =>
        Map.TryGetValue(role?.Trim().ToUpperInvariant() ?? "", out var permissions) ? permissions : ReadOnlySet;
}
