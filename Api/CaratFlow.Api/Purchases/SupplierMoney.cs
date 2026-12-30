using System.Globalization;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Sales.Billing;

namespace CaratFlow.Api.Purchases;

/// <summary>Money to a supplier, or back from one: one mode, a reference unless it is cash, and a cheque's date (D27).</summary>
internal sealed record SupplierMoney(string Mode, decimal Amount, string? Reference, DateOnly? ChequeDate, string? Note)
{
    /// <summary>Amounts are never rounded: too many decimals is an error.</summary>
    public static SupplierMoney Check(string? mode, decimal? amount, string? reference, DateOnly? chequeDate, string? note, FieldErrors errors)
    {
        mode = FieldErrors.Clean(mode)?.ToUpperInvariant() ?? "";
        (reference, note) = (FieldErrors.Clean(reference), FieldErrors.Clean(note));
        if (mode.Length == 0) errors.Add(MessageCodes.FieldRequired, "mode");
        else if (mode == PaymentModes.Card || !PaymentModes.All.Contains(mode)) errors.Add(MessageCodes.ValidationError, "mode");
        if (amount is null) errors.Add(MessageCodes.FieldRequired, "amount");
        else if (amount <= 0) errors.Add(MessageCodes.ValueMustBePositive, "amount");
        else errors.Decimal("amount", amount, 14, 2);
        if (PaymentModes.NeedsReference(mode)) errors.Required("reference", reference);
        errors.MaxLength("reference", reference, 60);
        errors.MaxLength("note", note, 200);
        if (mode == PaymentModes.Cheque && chequeDate is null) errors.Add(MessageCodes.FieldRequired, "chequeDate");
        if (mode != PaymentModes.Cheque && chequeDate is not null) errors.Add(MessageCodes.ValidationError, "chequeDate");
        return new SupplierMoney(mode, amount ?? 0m, reference, chequeDate, note);
    }

    public void CheckChequeDate(DateOnly today)
    {
        var (from, to) = (ChequeDates.Earliest(today), ChequeDates.Latest(today));
        if (ChequeDate is { } date && (date < from || date > to))
            AppErrors.Validation(MessageCodes.SupplierChequeDate, "chequeDate", new { from = Shown(from), to = Shown(to) });
    }

    private static string Shown(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
