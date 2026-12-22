using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Core.Branches;

/// <summary>Row of <c>core.branches</c>.</summary>
public sealed class Branch : IHasRowVersion
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    /// <summary>Short display name (menus, the top bar).</summary>
    public string Name { get; set; } = "";
    /// <summary>The name as on the GST registration: what a tax invoice shows.</summary>
    public string? LegalName { get; set; }
    public string? Gstin { get; set; }
    public string? BisLicenseNo { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? Pincode { get; set; }
    /// <summary>Decides CGST + SGST or IGST. Set when the branch is added; later only <c>client set-branch-state</c> changes it.</summary>
    public string? StateCode { get; set; }
    public string? InvoicePrefix { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public int? RowVersion { get; set; }
}

public sealed record BranchListItem(
    long Id, string Code, string Name, string? City, string? StateCode, string? Gstin, string? InvoicePrefix, bool IsDefault, bool IsActive);

public sealed record BranchDto(
    long Id, string Code, string Name, string? LegalName, string? Gstin, string? BisLicenseNo, string? Phone, string? Address,
    string? City, string? Pincode, string? StateCode, string? InvoicePrefix, bool IsDefault, bool IsActive, int RowVersion);

/// <param name="StateCode">Read on add only; afterwards the stored state stays, whatever is sent.</param>
/// <param name="Code">Read on add only.</param>
/// <param name="IsActive">Omitted: active on add, unchanged on update.</param>
public sealed record BranchSaveItem(
    long? Id, string? Code, string? Name, string? LegalName, string? Gstin, string? BisLicenseNo, string? Phone, string? Address,
    string? City, string? Pincode, string? StateCode, string? InvoicePrefix, bool? IsActive, int? RowVersion);
