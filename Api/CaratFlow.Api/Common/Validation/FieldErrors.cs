using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;

namespace CaratFlow.Api.Common.Validation;

/// <summary>
/// Collects INLINE field errors so the user sees ALL of them after one save, not one per round trip.
/// Field names are the UI's (camelCase), so cf-form puts each message under its field.
/// </summary>
public sealed class FieldErrors
{
    private readonly List<AppErrorDetail> _errors = [];

    public bool Any => _errors.Count > 0;

    /// <summary>What was collected, for a caller that lists errors instead of throwing them (stock import, D25).</summary>
    public IReadOnlyList<AppErrorDetail> Details => _errors;

    public void Add(string code, string field, object? parameters = null) =>
        _errors.Add(AppErrors.Detail(code, field, parameters));

    public void Add(AppErrorDetail error) => _errors.Add(error);

    public bool Has(string field) => _errors.Any(e => e.Field == field);

    public void Required(string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) Add(MessageCodes.FieldRequired, field);
    }

    public void MaxLength(string field, string? value, int max)
    {
        if (value is not null && value.Length > max) Add(MessageCodes.FieldTooLong, field, new { max });
    }

    /// <summary>
    /// Never round user input silently (AGENTS.md "Money, gold and numbers"): a value with more decimals than
    /// the column stores is an error, and so is one too large for NUMERIC(precision, scale).
    /// </summary>
    public void Decimal(string field, decimal? value, int precision, int scale, bool allowNegative = false)
    {
        if (value is not { } v) return;
        if (!allowNegative && v < 0) Add(MessageCodes.ValueNegative, field);
        else if (Math.Round(v, scale, MidpointRounding.AwayFromZero) != v) Add(MessageCodes.TooManyDecimals, field, new { scale });
        else if (Math.Abs(v) >= Pow10(precision - scale)) Add(MessageCodes.ValueTooLarge, field);
    }

    /// <summary>Throws one 422 with every collected error (does nothing when there are none).</summary>
    public void ThrowIfAny()
    {
        if (Any) AppErrors.ValidationMany(_errors);
    }

    private static decimal Pow10(int n)
    {
        var result = 1m;
        for (var i = 0; i < n; i++) result *= 10;
        return result;
    }

    /// <summary>Trims; blank → null. Optional text columns never store "".</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
