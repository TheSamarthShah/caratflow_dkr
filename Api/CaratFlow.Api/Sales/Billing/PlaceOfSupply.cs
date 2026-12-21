namespace CaratFlow.Api.Sales.Billing;

/// <param name="StateCode">The state stored on the bill.</param>
/// <param name="StateAssumed">The customer gave no state, so the branch's was used: the counter shows this.</param>
public sealed record PlaceOfSupplyResult(string StateCode, bool IsInterState, bool StateAssumed);

/// <summary>Decides CGST + SGST or IGST for a bill. Pure.</summary>
public static class PlaceOfSupply
{
    /// <summary>
    /// Inter-state (IGST) when the customer's state differs from the branch's. No customer state: the branch's state.
    /// <para>
    /// CA Q6 IS OPEN: is the customer's state the right test for a sale handed over at the counter, or is that always
    /// the branch's state? A different answer changes only this function (and the golden bills).
    /// </para>
    /// </summary>
    public static PlaceOfSupplyResult Decide(string? customerState, string branchState) =>
        customerState is null
            ? new PlaceOfSupplyResult(branchState, IsInterState: false, StateAssumed: true)
            : new PlaceOfSupplyResult(customerState, customerState != branchState, StateAssumed: false);

    /// <summary>A GST state code: exactly two digits.</summary>
    public static bool IsStateCode(string? code) =>
        code is { Length: 2 } && char.IsAsciiDigit(code[0]) && char.IsAsciiDigit(code[1]);
}
