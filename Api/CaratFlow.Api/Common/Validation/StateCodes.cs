namespace CaratFlow.Api.Common.Validation;

/// <summary>The one rule for a GST state code: parties, walk-ins and branches (the CLI) all use it.</summary>
public static class StateCodes
{
    /// <summary>Exactly two digits.</summary>
    public static bool IsValid(string? code) =>
        code is { Length: 2 } && char.IsAsciiDigit(code[0]) && char.IsAsciiDigit(code[1]);
}
