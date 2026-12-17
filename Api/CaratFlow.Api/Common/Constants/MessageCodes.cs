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

    // Posted documents (D6)
    /// <summary>A posted or void document cannot be edited or deleted (HTTP 409).</summary>
    public const string DocumentPosted = "DOCUMENT_POSTED";
    /// <summary>A void needs a non-blank reason (HTTP 422, field <c>reason</c>).</summary>
    public const string VoidReasonRequired = "VOID_REASON_REQUIRED";
    /// <summary>Only the client's owner may void a posted document (HTTP 403).</summary>
    public const string VoidOwnerOnly = "VOID_OWNER_ONLY";
    /// <summary>Only a posted document can be voided; a draft is edited or deleted (HTTP 409).</summary>
    public const string DocumentNotPosted = "DOCUMENT_NOT_POSTED";

    // Personal data (D7)
    /// <summary>Not a valid PAN (AAAAA9999A) (HTTP 422, field <c>pan</c>).</summary>
    public const string PanInvalid = "PAN_INVALID";
    /// <summary>A stored PAN could not be decrypted: wrong/missing key or tampered data (HTTP 500).</summary>
    public const string PanDecryptFailed = "PAN_DECRYPT_FAILED";

    // Login and client access
    /// <summary>Unknown client, login or wrong password. One code for all, so it reveals nothing.</summary>
    public const string LoginFailed = "LOGIN_FAILED";
    public const string ClientSuspended = "CLIENT_SUSPENDED";
    public const string BranchNotAvailable = "BRANCH_NOT_AVAILABLE";
    /// <summary>The user's role does not allow this action (HTTP 403; <c>field</c> set for a field-level right).</summary>
    public const string PermissionDenied = "PERMISSION_DENIED";

    // Passwords (D14)
    /// <summary>Right password, but it was reset: set a new one first (HTTP 403, after the password is proven).</summary>
    public const string PasswordChangeRequired = "PASSWORD_CHANGE_REQUIRED";
    /// <summary>The current password typed in "change my password" is wrong (HTTP 422, field <c>currentPassword</c>).</summary>
    public const string PasswordCurrentWrong = "PASSWORD_CURRENT_WRONG";
    /// <summary>Shorter than the minimum, param <c>min</c> (HTTP 422, field <c>newPassword</c>).</summary>
    public const string PasswordTooShort = "PASSWORD_TOO_SHORT";
    /// <summary>Longer than the maximum, param <c>max</c> (HTTP 422, field <c>newPassword</c>).</summary>
    public const string PasswordTooLong = "PASSWORD_TOO_LONG";
    /// <summary>The new password is the current one (HTTP 422, field <c>newPassword</c>).</summary>
    public const string PasswordSameAsCurrent = "PASSWORD_SAME_AS_CURRENT";
    /// <summary>Reset of one's own password: use "change my password", which asks for the current one (HTTP 422).</summary>
    public const string PasswordResetSelf = "PASSWORD_RESET_SELF";

    // Staff users (D14)
    public const string UserNotFound = "USER_NOT_FOUND";
    /// <summary>Another user already has this login name (HTTP 422, field <c>id</c>).</summary>
    public const string UserLoginExists = "USER_LOGIN_EXISTS";
    /// <summary>Login names: 3-60 of a-z 0-9 . _ - (HTTP 422, field <c>id</c>).</summary>
    public const string UserLoginInvalid = "USER_LOGIN_INVALID";
    /// <summary>Not one of the roles (HTTP 422, field <c>role</c>).</summary>
    public const string UserRoleInvalid = "USER_ROLE_INVALID";
    /// <summary>The change would leave the client without an active OWNER (HTTP 422).</summary>
    public const string UserLastOwner = "USER_LAST_OWNER";
    /// <summary>Nobody changes their own role (HTTP 422, field <c>role</c>).</summary>
    public const string UserOwnRole = "USER_OWN_ROLE";
    /// <summary>Nobody deactivates themselves (HTTP 422, field <c>isActive</c>).</summary>
    public const string UserSelfDeactivate = "USER_SELF_DEACTIVATE";
    /// <summary>Only an OWNER creates or changes an OWNER, or resets an OWNER's password (HTTP 403).</summary>
    public const string UserOwnerOnly = "USER_OWNER_ONLY";
    /// <summary>
    /// The user row was saved in the client DB but the login (control DB) was not: the user can't sign in yet.
    /// Saving the same user again creates the missing login (HTTP 503).
    /// </summary>
    public const string UserLoginNotCreated = "USER_LOGIN_NOT_CREATED";

    // Grid captions
    public const string CfGridDeleted = "CF_GRID_DELETED";
    public const string SaleRate = "SALE_RATE";
    public const string SaleLines = "SALE_LINES";
    public const string SaleMaking = "SALE_MAKING";
    public const string SaleAmount = "SALE_AMOUNT";
    public const string SaleDemo = "SALE_DEMO";
    public const string SaleScanHint = "SALE_SCAN_HINT";
    public const string SaleGrossError = "SALE_GROSS_ERROR";
    public const string SaleMakingError = "SALE_MAKING_ERROR";
    public const string CfGridOperator = "CF_GRID_OPERATOR";
    public const string CfGridContains = "CF_GRID_contains";
    public const string CfGridStartsWith = "CF_GRID_startsWith";
    public const string CfGridEndsWith = "CF_GRID_endsWith";
    public const string CfGridEq = "CF_GRID_eq";
    public const string CfGridNe = "CF_GRID_ne";
    public const string CfGridGt = "CF_GRID_gt";
    public const string CfGridLt = "CF_GRID_lt";
    public const string CfGridBetween = "CF_GRID_between";
    public const string CfGridEmpty = "CF_GRID_empty";
    public const string CfGridIn = "CF_GRID_in";
    public const string CfGridTo = "CF_GRID_TO";
    public const string CfGridAny = "CF_GRID_ANY";
    public const string CfGridApply = "CF_GRID_APPLY";
    public const string CfGridClear = "CF_GRID_CLEAR";
    public const string CfGridLoading = "CF_GRID_LOADING";
    public const string CfGridNo = "CF_GRID_NO";
    public const string CfGridSelect = "CF_GRID_SELECT";
    public const string CfGridFilter = "CF_GRID_FILTER";
    public const string CfGridActions = "CF_GRID_ACTIONS";
    public const string CfGridDate = "CF_GRID_DATE";
    public const string DevGridClient = "DEV_GRID_CLIENT";
    public const string DevGridServer = "DEV_GRID_SERVER";
    public const string DevGridTags = "DEV_GRID_TAGS";
    public const string TagItem = "TAG_ITEM";
    public const string TagRowVersion = "TAG_ROW_VERSION";
    public const string View = "view";

    // Lookups (POST /api/lookup/{id})
    /// <summary>No lookup with that id is registered on the server (HTTP 404).</summary>
    public const string LookupNotRegistered = "LOOKUP_NOT_REGISTERED";
    /// <summary>A required lookup param (e.g. metal type) was empty (HTTP 422, field <c>params.x</c>).</summary>
    public const string LookupParamRequired = "LOOKUP_PARAM_REQUIRED";

    // Field validation (INLINE, field = the UI field name)
    public const string FieldTooLong = "FIELD_TOO_LONG";
    public const string ValueNegative = "VALUE_NEGATIVE";
    /// <summary>More decimals than the column stores: never rounded silently (HTTP 422).</summary>
    public const string TooManyDecimals = "TOO_MANY_DECIMALS";
    public const string ValueTooLarge = "VALUE_TOO_LARGE";
    public const string CodeInvalid = "CODE_INVALID";
    public const string PhoneInvalid = "PHONE_INVALID";
    public const string EmailInvalid = "EMAIL_INVALID";
    public const string GstinInvalid = "GSTIN_INVALID";
    /// <summary>The GSTIN's first two digits name another state than the state code (HTTP 422, field <c>stateCode</c>).</summary>
    public const string GstinStateMismatch = "GSTIN_STATE_MISMATCH";
    public const string StateCodeInvalid = "STATE_CODE_INVALID";

    // Masters (D12)
    /// <summary>Masters are never deleted; deactivate them instead (HTTP 422).</summary>
    public const string MasterDeleteNotAllowed = "MASTER_DELETE_NOT_ALLOWED";

    // Core module
    public const string PartyCreated = "PARTY_CREATED";
    public const string PartyNotFound = "PARTY_NOT_FOUND";
    /// <summary>Another party already uses this code (HTTP 422, field <c>partyCode</c>).</summary>
    public const string PartyCodeExists = "PARTY_CODE_EXISTS";
    /// <summary>A party needs at least one role: customer, supplier, labour or hallmark centre (field <c>isCustomer</c>).</summary>
    public const string PartyRoleRequired = "PARTY_ROLE_REQUIRED";

    // Shared validation
    /// <summary>Must be greater than zero (a rate, a weight that can't be 0).</summary>
    public const string ValueMustBePositive = "VALUE_MUST_BE_POSITIVE";
    /// <summary>"To" date before "from" date (field <c>toDate</c>).</summary>
    public const string DateRangeInvalid = "DATE_RANGE_INVALID";
    /// <summary>Date range longer than allowed, param <c>days</c> (field <c>toDate</c>).</summary>
    public const string DateRangeTooLong = "DATE_RANGE_TOO_LONG";

    // Daily rates (D12: add-only)
    public const string RateNotFound = "RATE_NOT_FOUND";
    /// <summary>Rates are never edited or deleted; enter a newer rate (HTTP 422; DB guard CFA01 → 409).</summary>
    public const string RateAddOnly = "RATE_ADD_ONLY";
    /// <summary>Buy rate above sell rate: almost always swapped fields (field <c>buyRatePerGram</c>).</summary>
    public const string RateBuyAboveSell = "RATE_BUY_ABOVE_SELL";
    /// <summary>effectiveFrom in the past (field <c>effectiveFrom</c>).</summary>
    public const string RateBackdated = "RATE_BACKDATED";
    /// <summary>Unknown or inactive purity (field <c>purityId</c>).</summary>
    public const string PurityNotFound = "PURITY_NOT_FOUND";

    // Change history (D15)
    /// <summary>audit.row_change is never updated, deleted or truncated (DB guard CFH01 → 409).</summary>
    public const string HistoryAppendOnly = "HISTORY_APPEND_ONLY";
    /// <summary>A table with change history refuses TRUNCATE (DB guard CFH02 → 409).</summary>
    public const string HistoryTruncateRefused = "HISTORY_TRUNCATE_REFUSED";
    /// <summary>The change history report was asked for a table without history (field <c>tableName</c>).</summary>
    public const string AuditTableInvalid = "AUDIT_TABLE_INVALID";
}
