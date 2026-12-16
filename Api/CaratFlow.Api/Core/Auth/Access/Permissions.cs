using System.Collections.Frozen;
using CaratFlow.Api.Common.Constants;

namespace CaratFlow.Api.Core.Auth.Access;

/// <summary>
/// Actions a user may perform. The names travel to the UI (session → <c>permissions</c>), which only hides
/// what is not allowed; the server enforces every one of them (<see cref="RequirePermissionAttribute"/> on
/// endpoints, <see cref="IUserAccess.Require"/> for checks inside a save payload).
/// </summary>
public static class Permissions
{
    public const string RatesView = "rates.view";
    public const string RatesAdd = "rates.add";
    /// <summary>A rate with "all branches" (branch_id NULL) overrides every branch's own rate (D12).</summary>
    public const string RatesAddAllBranches = "rates.addAllBranches";

    public const string PartiesView = "parties.view";
    /// <summary>Add a party or change its ordinary fields.</summary>
    public const string PartiesEdit = "parties.edit";
    /// <summary>Change the credit limit (₹) or metal limit (g): they decide how much a party can take on credit.</summary>
    public const string PartiesLimits = "parties.limits";
    /// <summary>Set is_active = false: the party disappears from billing lookups.</summary>
    public const string PartiesDeactivate = "parties.deactivate";

    public const string LookupSearch = "lookup.search";

    /// <summary>D6: only the provisioned owner. The void SQL checks the role again inside its transaction.</summary>
    public const string DocumentsVoid = "documents.void";
}

/// <summary>
/// Role → permissions. The one place the matrix lives (docs/decisions.md D14). A role that is not listed
/// here, e.g. the column default <c>STAFF</c> or a typo, gets <see cref="ReadOnly"/>: an unknown role must
/// never be able to change data.
/// </summary>
public static class RolePermissions
{
    public static readonly FrozenSet<string> ReadOnly = FrozenSet.Create(
        Permissions.RatesView, Permissions.PartiesView, Permissions.LookupSearch);

    private static readonly FrozenSet<string> Cashier = FrozenSet.Create(
        [.. ReadOnly, Permissions.PartiesEdit]);

    private static readonly FrozenSet<string> Manager = FrozenSet.Create(
        [.. Cashier, Permissions.RatesAdd, Permissions.PartiesLimits, Permissions.PartiesDeactivate]);

    private static readonly FrozenSet<string> Admin = FrozenSet.Create(
        [.. Manager, Permissions.RatesAddAllBranches]);

    private static readonly FrozenSet<string> Owner = FrozenSet.Create(
        [.. Admin, Permissions.DocumentsVoid]);

    // FrozenDictionary/FrozenSet (.NET 8): read-optimised immutable collections, built once at startup.
    private static readonly FrozenDictionary<string, FrozenSet<string>> ByRole = new Dictionary<string, FrozenSet<string>>
    {
        [Roles.Owner] = Owner,
        [Roles.Admin] = Admin,
        [Roles.Manager] = Manager,
        [Roles.Cashier] = Cashier,
        [Roles.Auditor] = ReadOnly, // read-only everywhere
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Exact match on the stored value: 'owner' or ' OWNER' is unknown, hence read-only.</summary>
    public static FrozenSet<string> For(string? role) =>
        role is not null && ByRole.TryGetValue(role, out var set) ? set : ReadOnly;
}
