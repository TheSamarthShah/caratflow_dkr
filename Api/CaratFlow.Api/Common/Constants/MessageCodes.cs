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
    public const string View = "view";

    // Core module
    public const string PartyCreated = "PARTY_CREATED";
    public const string PartyNotFound = "PARTY_NOT_FOUND";
}
