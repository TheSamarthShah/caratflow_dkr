using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;

namespace CaratFlow.Api.Sales.Billing;

/// <summary>
/// Section 186 of the Income-tax Act 2025 in one place, for bills and for receipts: cash must stay BELOW the limit from one
/// person in one day, and for one transaction on all days together. Pure.
/// <para>ASSUMPTION for the CA (D24): one transaction is one bill, and an opening balance is one transaction.</para>
/// </summary>
public static class CashLimitCheck
{
    /// <param name="earlier">Cash already taken from this person today: bills and receipts, all branches.</param>
    /// <param name="code">The refusal's words: a bill's, or a receipt's.</param>
    /// <returns>Null when it is allowed. Taking no cash always is, whatever was taken earlier.</returns>
    public static AppErrorDetail? OneDay(
        decimal earlier, decimal cash, BillComplianceSettings settings, string field = "payments", string code = MessageCodes.CashLimitReached) =>
        cash > 0 && earlier + cash >= settings.CashPerPersonPerDayLimit
            ? AppErrors.Detail(code, field, new { limit = settings.CashPerPersonPerDayLimit, earlier, cash })
            : null;

    /// <param name="before">Cash for this bill so far, on all days.</param>
    /// <param name="after">The same with the money taken now, or with the credit the bill uses now.</param>
    /// <param name="billNo">Its number, or a message key for an opening balance. Null: the bill being posted.</param>
    /// <returns>Null when it is allowed. A bill that is not getting more cash now is never the reason to refuse.</returns>
    public static AppErrorDetail? OneBill(
        decimal before, decimal after, object? billNo, BillComplianceSettings settings, string field = "payments") =>
        after > before && after >= settings.CashPerPersonPerDayLimit
            ? AppErrors.Detail(billNo is null ? MessageCodes.CashThisBillLimitReached : MessageCodes.CashBillLimitReached, field,
                new { limit = settings.CashPerPersonPerDayLimit, total = after, bill = billNo })
            : null;
}
