using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Validation;

namespace CaratFlow.Api.Common.Data;

/// <summary>
/// The shape every single-record master save shares (D12): exactly one add OR one update, never a delete
/// (deactivate instead), an update carries its id and row version (D4), and a code is upper-case letters,
/// digits and <c>/ _ -</c>.
/// </summary>
public static partial class MasterSave
{
    /// <summary>The one item of a master save, and whether it is an add.</summary>
    public static (T Item, bool IsAdd) Single<T>(SaveObj<T> changes, Func<T, long?> id, Func<T, int?> rowVersion)
    {
        if (changes.Delete.Count > 0) AppErrors.BusinessRule(MessageCodes.MasterDeleteNotAllowed);
        if (changes.Add.Count + changes.Update.Count != 1) AppErrors.Validation(MessageCodes.ValidationError, field: "changes");

        var isAdd = changes.Add.Count == 1;
        var item = isAdd ? changes.Add[0] : changes.Update[0];
        if (!isAdd && (id(item) is null || rowVersion(item) is null)) AppErrors.Validation(MessageCodes.ValidationError, field: "rowVersion");
        return (item, isAdd);
    }

    public static MasterSaveResponse<long> Response(SaveResult<long> result) => new(
        result.InsertedKeys,
        (result.RowVersions ?? new Dictionary<long, int>()).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value));

    /// <summary>Required, at most <paramref name="max"/> characters, <see cref="CodePattern"/>.</summary>
    public static void Code(FieldErrors errors, string field, string code, int max)
    {
        errors.Required(field, code);
        errors.MaxLength(field, code, max);
        if (code.Length > 0 && !CodePattern().IsMatch(code)) errors.Add(MessageCodes.CodeInvalid, field);
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9/_-]*$")]
    private static partial Regex CodePattern();
}
