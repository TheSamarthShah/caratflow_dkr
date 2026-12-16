using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Core.Parties;

/// <summary>Row of <c>core.parties</c> (Dapper maps snake_case columns with MatchNamesWithUnderscores).</summary>
public sealed class Party : IHasRowVersion
{
    public long Id { get; set; }
    public long? BranchId { get; set; }            // NULL = shared by every branch (D12: the default for new parties)
    public string PartyCode { get; set; } = "";
    public string Name { get; set; } = "";
    public string? TradeName { get; set; }
    public string? Phone { get; set; }
    public string? AltPhone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? StateCode { get; set; }
    public bool IsCustomer { get; set; }
    public bool IsSupplier { get; set; }
    public bool IsLabour { get; set; }
    public bool IsHallmarkCenter { get; set; }
    public string? Gstin { get; set; }
    public byte[]? PanEnc { get; set; }             // D7: AES-GCM, never plain text
    public byte[]? PanHmac { get; set; }
    public string? PanLast4 { get; set; }
    public decimal CreditLimitInr { get; set; }     // NUMERIC(14,2)
    public decimal MetalLimitGrams { get; set; }    // NUMERIC(12,3)
    public bool IsActive { get; set; } = true;
    public int? RowVersion { get; set; }
}

/// <summary>One row of the party list grid.</summary>
public sealed record PartyListItem(
    long Id,
    string PartyCode,
    string Name,
    string? Phone,
    string? City,
    string? Gstin,
    bool IsCustomer,
    bool IsSupplier,
    bool IsLabour,
    bool IsHallmarkCenter,
    bool IsActive);

/// <summary>A party as the form loads it. The PAN itself never leaves the server: only its last 4.</summary>
public sealed record PartyDto(
    long Id,
    string PartyCode,
    string Name,
    string? TradeName,
    string? Phone,
    string? AltPhone,
    string? Email,
    string? Address,
    string? City,
    string? StateCode,
    bool IsCustomer,
    bool IsSupplier,
    bool IsLabour,
    bool IsHallmarkCenter,
    string? Gstin,
    string? PanLast4,
    decimal CreditLimitInr,
    decimal MetalLimitGrams,
    bool IsActive,
    int RowVersion);

/// <summary>
/// A party as the form saves it. <see cref="Pan"/> is write-only: sent only when the user typed a new one
/// (<see cref="PanChanged"/>), otherwise the stored PAN stays as it is.
/// </summary>
public sealed record PartySaveItem(
    long? Id,
    string? PartyCode,
    string? Name,
    string? TradeName,
    string? Phone,
    string? AltPhone,
    string? Email,
    string? Address,
    string? City,
    string? StateCode,
    bool IsCustomer,
    bool IsSupplier,
    bool IsLabour,
    bool IsHallmarkCenter,
    string? Gstin,
    string? Pan,
    bool PanChanged,
    decimal? CreditLimitInr,
    decimal? MetalLimitGrams,
    bool? IsActive, // omitted = active on add, unchanged on update (never deactivate by accident)
    int? RowVersion);
