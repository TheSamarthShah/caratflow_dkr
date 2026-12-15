namespace CaratFlow.Api.Common.Constants;

public static class MessageCodes
{
    public const string Success = "SUCCESS";
    public const string NotFound = "NOT_FOUND";
    public const string DuplicateRecord = "DUPLICATE_RECORD";
    public const string RecordInUse = "RECORD_IN_USE";
    public const string ValidationError = "VALIDATION_ERROR";
    public const string Unauthorized = "UNAUTHORIZED";
    public const string Forbidden = "FORBIDDEN";
    public const string InternalError = "INTERNAL_ERROR";
    public const string FieldRequired = "FIELD_REQUIRED";

    /// <summary>Row changed or was deleted by someone else since it was loaded (HTTP 409).</summary>
    public const string ConcurrencyConflict = "CONCURRENCY_CONFLICT";

    // Core module
    public const string PartyCreated = "PARTY_CREATED";
    public const string PartyNotFound = "PARTY_NOT_FOUND";
}
