namespace CaratFlow.Api.Sales.Billing;

/// <summary>Bound from the optional <c>Billing</c> config section; the defaults apply without it.</summary>
public sealed class BillingSettings
{
    public const string Section = "Billing";

    /// <summary>
    /// The row of <c>core.tax_rules</c> that taxes every line. The ONLY place that names it; the percentages come from
    /// the row. It must be active, or no bill can be priced (<c>TAX_RULE_NOT_AVAILABLE</c>).
    /// </summary>
    public string TaxRuleCode { get; init; } = "GST_3_JEWELLERY";

    public BillComplianceSettings Compliance { get; init; } = new();
}
