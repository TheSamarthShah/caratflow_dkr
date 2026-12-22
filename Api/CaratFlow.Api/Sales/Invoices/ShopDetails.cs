using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Validation;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// Whether the branch can issue a tax invoice (GST rule 46: the supplier's name, address and GSTIN; and a number, which
/// needs the prefix). Posting refuses these problems; calculate and save return them as warnings, so the cashier learns
/// it on the first scan, not with the customer waiting to pay (D18).
/// </summary>
public static class ShopDetails
{
    /// <summary>
    /// At most two messages: ONE <c>SHOP_DETAILS_MISSING</c> naming everything missing (several warnings would push the
    /// PAN and cash warnings out of view on a small counter screen), and <c>GSTIN_STATE_MISMATCH</c> when the stored GSTIN
    /// belongs to another state. A GSTIN that is not even well-formed counts as missing.
    /// </summary>
    public static IReadOnlyList<AppErrorDetail> Problems(BillingBranch branch)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(branch.LegalName)) missing.Add("BRANCH_LEGAL_NAME");
        if (string.IsNullOrWhiteSpace(branch.Address)) missing.Add("BRANCH_ADDRESS");
        if (branch.Gstin is null || !Gstin.IsValid(branch.Gstin)) missing.Add("BRANCH_GSTIN");
        if (branch.InvoicePrefix is null) missing.Add("BRANCH_INVOICE_PREFIX");

        var problems = new List<AppErrorDetail>(2);
        if (missing.Count > 0)
            problems.Add(AppErrors.Detail(MessageCodes.ShopDetailsMissing, parameters: new { branch = branch.Name, missing = new MessageKeys(missing) }));
        if (branch.Gstin is { } gstin && Gstin.IsValid(gstin) && Gstin.ContradictsState(gstin, branch.StateCode))
            problems.Add(AppErrors.Detail(MessageCodes.GstinStateMismatch, parameters: new { state = Gstin.StateOf(gstin) }));
        return problems;
    }

    /// <summary>The seller's address as a bill prints it: the street address, then "city - PIN" on the next line.</summary>
    public static string? PrintedAddress(BillingBranch branch)
    {
        var cityLine = string.Join(" - ", new[] { branch.City, branch.Pincode }.Where(p => p is not null));
        var lines = new[] { branch.Address, cityLine.Length > 0 ? cityLine : null }.Where(l => l is not null).ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }
}
