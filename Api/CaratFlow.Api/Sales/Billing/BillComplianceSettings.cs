namespace CaratFlow.Api.Sales.Billing;

/// <summary>
/// Limits on a bill, in rupees: the law's, and one shop policy. Settings, not constants: the government changes them (D18).
/// <para>
/// The client database also has a seeded setting <c>core.system_settings.kyc_pan_threshold_inr</c>. It is NOT used:
/// nothing reads it, and <see cref="PanAbove"/> wins (D18). Don't connect the two; the seed row goes in a later clean-up.
/// </para>
/// </summary>
public sealed class BillComplianceSettings
{
    /// <summary>Section 186, Income-tax Act 2025: cash from one person in one day must stay BELOW this.</summary>
    public decimal CashPerPersonPerDayLimit { get; init; } = 200_000m;

    /// <summary>
    /// OUR SHOP POLICY, NOT LAW: cash of this much or more on one bill needs a phone or a party. Without one the person
    /// can't be recognised on their next bill, and the daily limit above could be walked around.
    /// </summary>
    public decimal CashNeedsPhoneFrom { get; init; } = 50_000m;

    /// <summary>Rule 159, Income-tax Rules 2026: a bill ABOVE this needs the buyer's PAN. Exactly this amount does not.</summary>
    public decimal PanAbove { get; init; } = 200_000m;

    /// <summary>
    /// OPEN CA QUESTION: does old gold count towards the PAN test? False (default, the stricter reading) tests the
    /// invoice total with GST BEFORE old gold; true tests what is left after old gold.
    /// </summary>
    public bool PanTestAfterOldGold { get; init; }

    /// <summary>GST rule 46: an unregistered buyer's name, address and state are needed FROM this taxable value.</summary>
    public decimal BuyerDetailsFrom { get; init; } = 50_000m;
}
