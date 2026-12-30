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

    // Inventory masters (purities, item categories, stone types)
    /// <summary>Another row already uses this code (HTTP 422, field <c>code</c>).</summary>
    public const string MasterCodeExists = "MASTER_CODE_EXISTS";
    public const string MasterNotFound = "MASTER_NOT_FOUND";
    /// <summary>A tag uses this purity: touch and metal are locked (field <c>touchPercent</c>; DB guard CFS03 → 409).</summary>
    public const string PurityInUse = "PURITY_IN_USE";
    /// <summary>A tag uses this category: its metal is locked (field <c>metalType</c>; DB guard CFS04 → 409).</summary>
    public const string CategoryInUse = "CATEGORY_IN_USE";
    /// <summary>Tag prefix must be 1–6 letters A–Z (field <c>tagPrefix</c>).</summary>
    public const string TagPrefixInvalid = "TAG_PREFIX_INVALID";
    /// <summary>Making type and value go together: both or neither (field <c>defaultMakingValue</c>).</summary>
    public const string MakingIncomplete = "MAKING_INCOMPLETE";
    /// <summary>A percent above 100 (field = the percent field).</summary>
    public const string PercentTooHigh = "PERCENT_TOO_HIGH";

    // Stock: tags (inventory.tag), movements and the claim
    public const string TagNotFound = "TAG_NOT_FOUND";
    /// <summary>The tag is SOLD or REMOVED: it can't be edited, moved or sold (HTTP 409; DB guard CFS01).</summary>
    public const string TagNotEditable = "TAG_NOT_EDITABLE";
    /// <summary>The save key belongs to a tag now at another branch; that tag is not shown (HTTP 409).</summary>
    public const string TagSaveKeyOtherBranch = "TAG_SAVE_KEY_OTHER_BRANCH";
    /// <summary>A calculated weight sent by the client differs from the server's (field = that weight, param <c>expected</c>).</summary>
    public const string WeightMismatch = "WEIGHT_MISMATCH";
    /// <summary>Net weight is 0 or less: the stones weigh as much as the piece (field <c>grossWt</c>).</summary>
    public const string NetWeightNotPositive = "NET_WEIGHT_NOT_POSITIVE";
    /// <summary>A stone line's amount is not weight × rate (field <c>stones[i].amount</c>, param <c>expected</c>).</summary>
    public const string StoneAmountMismatch = "STONE_AMOUNT_MISMATCH";
    /// <summary>HUID: exactly 6 letters or digits (field <c>huids[i]</c>).</summary>
    public const string HuidInvalid = "HUID_INVALID";
    /// <summary>The HUID is on another IN_STOCK tag (field <c>huids[i]</c>, param <c>tagNo</c>).</summary>
    public const string HuidDuplicate = "HUID_DUPLICATE";
    /// <summary>Warning only: the tag was saved without a HUID.</summary>
    public const string HuidMissing = "HUID_MISSING";
    /// <summary>The purity's metal differs from the category's (field <c>purityId</c>).</summary>
    public const string PurityMetalMismatch = "PURITY_METAL_MISMATCH";
    /// <summary>Unknown or inactive category / stone type / supplier (field names the input).</summary>
    public const string CategoryNotFound = "CATEGORY_NOT_FOUND";
    public const string StoneTypeNotFound = "STONE_TYPE_NOT_FOUND";
    public const string SupplierNotFound = "SUPPLIER_NOT_FOUND";
    /// <summary>Removing a tag needs a reason (field <c>reason</c>).</summary>
    public const string RemoveReasonRequired = "REMOVE_REASON_REQUIRED";
    /// <summary>Transfer target is this branch, unknown or inactive (field <c>toBranchId</c>).</summary>
    public const string TransferBranchInvalid = "TRANSFER_BRANCH_INVALID";
    /// <summary>Billing: the tag is not IN_STOCK in this branch any more, e.g. another counter sold it (HTTP 409, param <c>tagNo</c>).</summary>
    public const string TagNotAvailable = "TAG_NOT_AVAILABLE";
    /// <summary>
    /// Billing: the tag is still IN_STOCK but changed since the counter scanned and priced it (its row_version moved).
    /// The counter re-scans and re-prices (HTTP 409, param <c>tagNo</c>).
    /// </summary>
    public const string TagChangedSinceScan = "TAG_CHANGED_SINCE_SCAN";
    /// <summary>inventory.stock_movement is never updated, deleted or truncated (DB guard CFS02 → 409).</summary>
    public const string StockMovementAppendOnly = "STOCK_MOVEMENT_APPEND_ONLY";
    /// <summary>The tag's stone weight is not the sum of its stone lines (DB guard CFS05 at commit).</summary>
    public const string TagStoneTotalMismatch = "TAG_STONE_TOTAL_MISMATCH";
    /// <summary>Saved: the new tag number, for the status line (param <c>tagNo</c>).</summary>
    public const string TagSaved = "TAG_SAVED";

    // Sales invoices (migration 112, D18): the POST check run at COMMIT
    /// <summary>Posted header totals differ from the sums of its lines, old gold or payments (DB check CFV01 → 422).</summary>
    public const string InvoiceTotalsMismatch = "INVOICE_TOTALS_MISMATCH";
    /// <summary>Posted with no line, or with an unpaid balance and no party, or overpaid (DB check CFV02 → 422).</summary>
    public const string InvoiceIncomplete = "INVOICE_INCOMPLETE";
    /// <summary>A posted line's tag was not claimed by this invoice with these weights (DB check CFV03 → 409).</summary>
    public const string InvoiceTagNotClaimed = "INVOICE_TAG_NOT_CLAIMED";

    // Billing: bill maths input and legal limits (Sales/Billing)
    /// <summary>The line's discount is above its making charge (field <c>lines[i].discountAmount</c>, param <c>max</c>).</summary>
    public const string DiscountExceedsMaking = "DISCOUNT_EXCEEDS_MAKING";
    /// <summary>Cash from one person in one day reaches section 186's limit (field <c>payments</c>, params <c>limit</c>, <c>earlier</c>, <c>cash</c>).</summary>
    public const string CashLimitReached = "CASH_LIMIT_REACHED";
    /// <summary>The bill is above Rule 159's limit and the buyer has no PAN (field <c>pan</c>, param <c>limit</c>).</summary>
    public const string PanRequired = "PAN_REQUIRED";
    /// <summary>GST rule 46: an unregistered buyer's name, address or state is missing (field names it, param <c>limit</c>).</summary>
    public const string BuyerDetailsRequired = "BUYER_DETAILS_REQUIRED";

    // Billing: what the server needs to price a bill (Sales/Invoices)
    /// <summary>No rate in force for a purity at this branch (HTTP 422, param <c>purity</c>).</summary>
    public const string RateNotSet = "RATE_NOT_SET";
    /// <summary>The branch has no 2-digit GST state code, so the tax type can't be decided (HTTP 422, param <c>branch</c>).</summary>
    public const string BranchStateInvalid = "BRANCH_STATE_INVALID";
    /// <summary>The tax rule named in the billing setting is missing, inactive or has no usable HSN (HTTP 422, param <c>code</c>).</summary>
    public const string TaxRuleNotAvailable = "TAX_RULE_NOT_AVAILABLE";
    /// <summary>Old gold needs exactly one active fine-reference purity for its metal (HTTP 422, param <c>metal</c>).</summary>
    public const string FinePurityNotSet = "FINE_PURITY_NOT_SET";
    /// <summary>Old metal other than gold or silver (field <c>oldGold[i].metalType</c>, param <c>metal</c>).</summary>
    public const string OldMetalNotAccepted = "OLD_METAL_NOT_ACCEPTED";

    // Billing: posting a draft (InvoicePostService)
    /// <summary>The bill now costs something else than the saved draft showed; save it again, then post (HTTP 409, params <c>oldNet</c>, <c>newNet</c>).</summary>
    public const string BillPriceChanged = "BILL_PRICE_CHANGED";
    /// <summary>Payments must equal the net payable: no balances yet (field <c>payments</c>, params <c>net</c>, <c>paid</c>).</summary>
    public const string BillNotFullyPaid = "BILL_NOT_FULLY_PAID";
    /// <summary>The old gold is worth more than the bill (field <c>oldGold</c>, param <c>excess</c>).</summary>
    public const string OldGoldExceedsBill = "OLD_GOLD_EXCEEDS_BILL";
    /// <summary>Shop policy: this much cash needs a phone or a party (field <c>custPhone</c>, param <c>limit</c>).</summary>
    public const string CashNeedsPhone = "CASH_NEEDS_PHONE";
    /// <summary>
    /// The branch lacks what a tax invoice must show: legal name, address, GSTIN or invoice prefix (D18). ONE message
    /// listing them all (param <c>missing</c>, captions; param <c>branch</c>). Refused at post, a warning before.
    /// </summary>
    public const string ShopDetailsMissing = "SHOP_DETAILS_MISSING";
    /// <summary>The signed-in branch was deactivated; its open sessions end at the next refresh (HTTP 422, param <c>branch</c>).</summary>
    public const string BranchInactive = "BRANCH_INACTIVE";
    /// <summary>The branch used all 999999 numbers of the financial year (HTTP 422, param <c>branch</c>).</summary>
    public const string InvoiceSeriesFull = "INVOICE_SERIES_FULL";

    // Billing: saving a new draft with its save key (InvoiceService)
    /// <summary>The save key belongs to a bill of another branch; that bill is not shown (HTTP 409, field <c>saveKey</c>).</summary>
    public const string InvoiceSaveKeyOtherBranch = "INVOICE_SAVE_KEY_OTHER_BRANCH";

    // Billing: printing a posted bill (InvoicePrintService, migration 115)
    /// <summary>Only a POSTED or VOID bill prints; a draft is posted first (HTTP 409).</summary>
    public const string InvoiceNotPosted = "INVOICE_NOT_POSTED";
    /// <summary>Posted before migration 113: the bill stored no seller details, so it can't be a tax invoice (HTTP 422, param <c>no</c>).</summary>
    public const string InvoiceNoSellerDetails = "INVOICE_NO_SELLER_DETAILS";
    /// <summary>sales.invoice_print is never updated, deleted or truncated (DB guard CFV04 → 409).</summary>
    public const string InvoicePrintAppendOnly = "INVOICE_PRINT_APPEND_ONLY";

    // Branch master (Core/Branches)
    /// <summary>Another branch has this code (field <c>code</c>, param <c>code</c>).</summary>
    public const string BranchCodeExists = "BRANCH_CODE_EXISTS";
    /// <summary>Invoice prefix: 1 to 4 capital letters (field <c>invoicePrefix</c>).</summary>
    public const string InvoicePrefixInvalid = "INVOICE_PREFIX_INVALID";
    /// <summary>Another branch uses this invoice prefix (field <c>invoicePrefix</c>, param <c>prefix</c>).</summary>
    public const string InvoicePrefixExists = "INVOICE_PREFIX_EXISTS";
    /// <summary>The branch has a posted or void bill in this financial year: its number series keeps its prefix (field <c>invoicePrefix</c>, param <c>year</c>).</summary>
    public const string InvoicePrefixLocked = "INVOICE_PREFIX_LOCKED";
    /// <summary>A PIN code is 6 digits and does not start with 0 (field <c>pincode</c>).</summary>
    public const string PincodeInvalid = "PINCODE_INVALID";
    /// <summary>The default branch can't be deactivated (field <c>isActive</c>).</summary>
    public const string BranchDefaultActive = "BRANCH_DEFAULT_ACTIVE";
    /// <summary>A branch with IN_STOCK tags can't be deactivated (field <c>isActive</c>, param <c>count</c>).</summary>
    public const string BranchHasStock = "BRANCH_HAS_STOCK";
    /// <summary>A branch with held draft bills can't be deactivated (field <c>isActive</c>, param <c>count</c>).</summary>
    public const string BranchHasDrafts = "BRANCH_HAS_DRAFTS";
    /// <summary>Active users have this as their home branch (field <c>isActive</c>, params <c>count</c>, <c>users</c>: up to 5 logins).</summary>
    public const string BranchHasUsers = "BRANCH_HAS_USERS";

    // Billing: voiding a posted bill (InvoiceVoidService, migration 116, D18 "Void")
    /// <summary>The database refused the void: this user's role may not void this document type (DB guard CFP04 → 403).</summary>
    public const string VoidRoleNotAllowed = "VOID_ROLE_NOT_ALLOWED";
    /// <summary>Only a POSTED bill can be voided; a held draft is deleted instead (HTTP 409).</summary>
    public const string InvoiceVoidNotPosted = "INVOICE_VOID_NOT_POSTED";
    /// <summary>The refunds must add up to exactly what was paid (field <c>refunds</c>, params <c>paid</c>, <c>refunded</c>).</summary>
    public const string VoidRefundMismatch = "VOID_REFUND_MISMATCH";
    /// <summary>The bill took old gold: the cashier confirms it was handed back (field <c>oldGoldReturned</c>, param <c>amount</c>).</summary>
    public const string VoidOldGoldNotConfirmed = "VOID_OLD_GOLD_NOT_CONFIRMED";
    /// <summary>A returning piece's HUID is on another IN_STOCK tag of this branch (HTTP 409, params <c>huid</c>, <c>tagNo</c>).</summary>
    public const string VoidHuidInStock = "VOID_HUID_IN_STOCK";
    /// <summary>The same, on a tag of another branch, whose tag number is not shown (D16) (HTTP 409, param <c>huid</c>).</summary>
    public const string VoidHuidInStockOtherBranch = "VOID_HUID_IN_STOCK_OTHER_BRANCH";
    /// <summary>
    /// The bill was voided before, with another reason, refunds, old-gold answer or by another user: money may already have
    /// gone back. Nothing changed now (HTTP 409, params <c>by</c>, <c>at</c> (IST), <c>refunds</c>).
    /// </summary>
    public const string InvoiceAlreadyVoided = "INVOICE_ALREADY_VOIDED";
    /// <summary>sales.invoice_refund is never updated, deleted or truncated (DB guard CFV05 → 409).</summary>
    public const string InvoiceRefundAppendOnly = "INVOICE_REFUND_APPEND_ONLY";
    /// <summary>A refund row outside the transaction that voids its bill (DB guard CFV06 → 409).</summary>
    public const string InvoiceRefundNotInVoid = "INVOICE_REFUND_NOT_IN_VOID";
    /// <summary>At COMMIT: a VOID bill's refunds differ from what was paid, a piece is not back, or old gold not confirmed (CFV07 → 422).</summary>
    public const string InvoiceVoidIncomplete = "INVOICE_VOID_INCOMPLETE";

    // Estimates (Sales/Estimates, migration 118, D19)
    /// <summary>An estimate is never changed or deleted: a changed offer is a new estimate (DB guard CFV08 → 409).</summary>
    public const string EstimateAppendOnly = "ESTIMATE_APPEND_ONLY";
    /// <summary>A line written after its estimate was saved (DB guard CFV09 → 409).</summary>
    public const string EstimateAlreadySaved = "ESTIMATE_ALREADY_SAVED";
    /// <summary>At COMMIT: no line, or totals that are not the sums of the rows (CFV10 → 422).</summary>
    public const string EstimateIncomplete = "ESTIMATE_INCOMPLETE";
    /// <summary>The price is not the one on the screen any more; nothing was saved (HTTP 409, params <c>oldNet</c>, <c>newNet</c>).</summary>
    public const string EstimatePriceChanged = "ESTIMATE_PRICE_CHANGED";
    /// <summary>An estimate needs the shop's name, address and number prefix, but no GSTIN (params <c>branch</c>, <c>missing</c>).</summary>
    public const string EstimateShopDetailsMissing = "ESTIMATE_SHOP_DETAILS_MISSING";
    /// <summary>The branch used up its 999999 estimate numbers of the financial year (param <c>branch</c>).</summary>
    public const string EstimateSeriesFull = "ESTIMATE_SERIES_FULL";
    /// <summary>The save key belongs to an estimate of another branch (HTTP 409).</summary>
    public const string EstimateSaveKeyOtherBranch = "ESTIMATE_SAVE_KEY_OTHER_BRANCH";
    /// <summary>A bill names an estimate that this branch does not have (field <c>estimateId</c>).</summary>
    public const string EstimateNotFound = "ESTIMATE_NOT_FOUND";
    /// <summary>An estimate number search ends in at most 6 digits (field <c>number</c>).</summary>
    public const string EstimateNumberTooLong = "ESTIMATE_NUMBER_TOO_LONG";

    // Stock counts (Inventory/Counts, migration 119, D20)
    /// <summary>An ended count never changes and no count is deleted (DB guard CFS06 → 409).</summary>
    public const string StockCountFinal = "STOCK_COUNT_FINAL";
    /// <summary>The database refused a scan into an ended count (CFS07 → 409). The API answers <see cref="StockCountEnded"/> before that.</summary>
    public const string StockCountNotOpen = "STOCK_COUNT_NOT_OPEN";
    /// <summary>Scans, start list and result are never changed or added later (DB guards CFS08, CFS09 → 409).</summary>
    public const string StockCountAppendOnly = "STOCK_COUNT_APPEND_ONLY";
    /// <summary>The branch already has an open count (HTTP 409).</summary>
    public const string StockCountAlreadyOpen = "STOCK_COUNT_ALREADY_OPEN";
    /// <summary>The count was closed or cancelled (HTTP 409, params <c>no</c>, <c>by</c>, <c>at</c> (IST)).</summary>
    public const string StockCountEnded = "STOCK_COUNT_ENDED";
    /// <summary>Cancelling a count needs a reason (field <c>reason</c>).</summary>
    public const string StockCountReasonRequired = "STOCK_COUNT_REASON_REQUIRED";

    // Posted bills list
    /// <summary>A bill number search ends in at most 6 digits (field <c>number</c>).</summary>
    public const string InvoiceNumberTooLong = "INVOICE_NUMBER_TOO_LONG";

    // Day close (Cash, migration 120, D21)
    /// <summary>Cash entries, counts and closings never change (DB guard CFC01 → 409).</summary>
    public const string CashAppendOnly = "CASH_APPEND_ONLY";
    /// <summary>A correction must be the opposite of an entry that is not itself a correction (CFC02, field <c>correctsId</c>).</summary>
    public const string CashCorrectionInvalid = "CASH_CORRECTION_INVALID";
    /// <summary>The entry was corrected before (field <c>correctsId</c>, params <c>by</c>, <c>at</c>).</summary>
    public const string CashAlreadyCorrected = "CASH_ALREADY_CORRECTED";
    /// <summary>Bank and owner entries need OWNER, ADMIN or MANAGER (cash.takeOut; DB guard CFC03 → 403).</summary>
    public const string CashRoleNotAllowed = "CASH_ROLE_NOT_ALLOWED";
    /// <summary>Money taken out at a closing outside that closing, or not adding up (DB guard CFC04 → 409).</summary>
    public const string CashClosingRowsLate = "CASH_CLOSING_ROWS_LATE";
    /// <summary>Opening money once the branch has a closing: it comes from the last count (CFC05, field <c>kind</c>).</summary>
    public const string CashOpeningAfterClosing = "CASH_OPENING_AFTER_CLOSING";
    /// <summary>The day is on or before the branch's last closing (CFC06 → 409, params <c>day</c>).</summary>
    public const string CashDayClosed = "CASH_DAY_CLOSED";
    /// <summary>The count is not the latest of its day, or a closing came after it: count again (CFC07 → 409).</summary>
    public const string CashCountNotLatest = "CASH_COUNT_NOT_LATEST";
    /// <summary>The difference is above the shop's limit: say why (CFC08, field <c>reason</c>, params <c>limit</c>).</summary>
    public const string CashReasonRequired = "CASH_REASON_REQUIRED";
    /// <summary>Only today or yesterday can be closed, never a future day (field <c>day</c>).</summary>
    public const string CashDayNotClosable = "CASH_DAY_NOT_CLOSABLE";
    /// <summary>Someone else closed the day (HTTP 409, params <c>day</c>, <c>by</c>, <c>at</c> (IST)).</summary>
    public const string CashAlreadyClosed = "CASH_ALREADY_CLOSED";
    /// <summary>More taken out than was counted (field <c>toBank</c>, params <c>counted</c>).</summary>
    public const string CashTakeOutTooMuch = "CASH_TAKE_OUT_TOO_MUCH";
    /// <summary>The kind and direction of a new entry don't go together (field <c>kind</c>).</summary>
    public const string CashKindInvalid = "CASH_KIND_INVALID";

    // Day summary (Summary, migration 123, D23)
    /// <summary>A stored summary, what it counted and an ended message never change (DB guards CFD01-CFD04 → 409).</summary>
    public const string SummaryFinal = "SUMMARY_FINAL";
    /// <summary>Only an active OWNER changes the summary settings (CFD05 → 403).</summary>
    public const string SummarySettingsOwnerOnly = "SUMMARY_SETTINGS_OWNER_ONLY";
    /// <summary>Not an Indian mobile number (CFD06, field <c>phone</c>).</summary>
    public const string SummaryPhoneInvalid = "SUMMARY_PHONE_INVALID";
    /// <summary>The number typed again is another one (field <c>phoneAgain</c>).</summary>
    public const string SummaryPhoneMismatch = "SUMMARY_PHONE_MISMATCH";
    /// <summary>The time is outside 12:00 to 23:55 (field <c>sendAt</c>).</summary>
    public const string SummaryTimeInvalid = "SUMMARY_TIME_INVALID";
    /// <summary>This server has no way to send yet, so sending can't be switched on (field <c>sendOn</c>).</summary>
    public const string SummaryCannotSend = "SUMMARY_CANNOT_SEND";
    /// <summary>A system actor is no person: never edited, never given a login (CFD07 → 409).</summary>
    public const string UserSystemFixed = "USER_SYSTEM_FIXED";

    // Stock import (Inventory/Import, migration 125, D25). The codes of its problem list are in ImportCodes.
    /// <summary>An import never changes and is never deleted (DB guard CFS11 → 409).</summary>
    public const string StockImportAppendOnly = "STOCK_IMPORT_APPEND_ONLY";
    /// <summary>An import and its ENTRY movements don't agree at COMMIT (DB guard CFS12 → 409).</summary>
    public const string StockImportIncomplete = "STOCK_IMPORT_INCOMPLETE";
    /// <summary>The same rows were imported before in this branch (params <c>no</c>, <c>at</c> (IST), <c>by</c>, <c>pieces</c>).</summary>
    public const string StockImportAlready = "STOCK_IMPORT_ALREADY";
    /// <summary>The same rows were imported before in another branch (D2: no details).</summary>
    public const string StockImportAlreadyElsewhere = "STOCK_IMPORT_ALREADY_ELSEWHERE";
    /// <summary>A stock count is open in this branch (params <c>no</c>, <c>at</c> (IST), <c>by</c>).</summary>
    public const string StockImportCountOpen = "STOCK_IMPORT_COUNT_OPEN";
    /// <summary>What would be imported now is not what was checked (HTTP 409).</summary>
    public const string StockImportCheckAgain = "STOCK_IMPORT_CHECK_AGAIN";
    /// <summary>No such import in this branch.</summary>
    public const string StockImportNotFound = "STOCK_IMPORT_NOT_FOUND";

    // Tag labels (Inventory/Labels, migration 126, D26)
    /// <summary>A stored label print never changes (DB guard CFS10 → 409).</summary>
    public const string LabelPrintAppendOnly = "LABEL_PRINT_APPEND_ONLY";
    /// <summary>Pieces that are not in stock in this branch any more: nothing was printed (HTTP 409, param <c>tags</c>).</summary>
    public const string LabelNotInStock = "LABEL_NOT_IN_STOCK";
    /// <summary>The label was printed since the screen last looked: nothing was printed now (HTTP 409, param <c>tags</c>).</summary>
    public const string LabelPrintedMeanwhile = "LABEL_PRINTED_MEANWHILE";
    /// <summary>More labels than one print may have (param <c>max</c>).</summary>
    public const string LabelTooMany = "LABEL_TOO_MANY";
    /// <summary>A measure of the label is outside its range (params <c>min</c>, <c>max</c>).</summary>
    public const string LabelSizeInvalid = "LABEL_SIZE_INVALID";
    /// <summary>A printable part lies outside the label, or on top of the other one.</summary>
    public const string LabelPartOutside = "LABEL_PART_OUTSIDE";

    // Udhaar (Ledger, migration 124, D24)
    /// <summary>Account rows and receipts never change (DB guard CFL01 → 409).</summary>
    public const string AccountAppendOnly = "ACCOUNT_APPEND_ONLY";
    /// <summary>A row the user's role may not write (DB guard CFL02 → 403).</summary>
    public const string AccountRoleNotAllowed = "ACCOUNT_ROLE_NOT_ALLOWED";
    /// <summary>A correction must be the exact opposite of something that is not itself a correction (CFL03).</summary>
    public const string AccountCorrectionInvalid = "ACCOUNT_CORRECTION_INVALID";
    /// <summary>The customer has a valid opening balance: correct that one first (CFL04 → 409).</summary>
    public const string OpeningExists = "OPENING_EXISTS";
    /// <summary>More cash than the opening advance itself (field <c>cash</c>, param <c>amount</c>).</summary>
    public const string OpeningCashTooMuch = "OPENING_CASH_TOO_MUCH";
    /// <summary>A receipt and its account row differ, or it names what is no open debt of this customer (CFL05 → 409).</summary>
    public const string AccountReceiptMismatch = "ACCOUNT_RECEIPT_MISMATCH";
    /// <summary>The account moved meanwhile: over the limit, or more paid back than there is (backstop CFL06 → 409).</summary>
    public const string AccountMoved = "ACCOUNT_MOVED";
    /// <summary>Rest on udhaar without a known customer (field <c>partyId</c>).</summary>
    public const string UdhaarNeedsParty = "UDHAAR_NEEDS_PARTY";
    /// <summary>Above the customer's limit (params <c>owes</c>, <c>rest</c>, <c>after</c>, <c>limit</c>, <c>over</c>).</summary>
    public const string UdhaarOverLimit = "UDHAAR_OVER_LIMIT";
    /// <summary>As <see cref="CashLimitReached"/>, for money taken on a receipt (field <c>amount</c>, the same params).</summary>
    public const string CashReceiptLimitReached = "CASH_RECEIPT_LIMIT_REACHED";
    /// <summary>Section 186: cash for the bill being posted, with the cash credit it uses (params <c>limit</c>, <c>total</c>).</summary>
    public const string CashThisBillLimitReached = "CASH_THIS_BILL_LIMIT_REACHED";
    /// <summary>Section 186: cash for one bill on all days (params <c>limit</c>, <c>total</c>, <c>bill</c>).</summary>
    public const string CashBillLimitReached = "CASH_BILL_LIMIT_REACHED";
    /// <summary>A customer with a balance can't be deactivated (field <c>isActive</c>, params <c>balance</c>).</summary>
    public const string PartyHasBalance = "PARTY_HAS_BALANCE";
    /// <summary>More than the customer owes: confirm that the rest is kept as credit (field <c>keepAsCredit</c>, params <c>owes</c>, <c>extra</c>).</summary>
    public const string ReceiptMoreThanOwed = "RECEIPT_MORE_THAN_OWED";
    /// <summary>What is due on a named bill changed since it was shown (HTTP 409, params <c>bill</c>, <c>due</c>).</summary>
    public const string ReceiptDueChanged = "RECEIPT_DUE_CHANGED";
    /// <summary>The parts add up to more than the receipt (field <c>bills</c>, params <c>amount</c>, <c>named</c>).</summary>
    public const string ReceiptPartsTooMuch = "RECEIPT_PARTS_TOO_MUCH";
    /// <summary>The save key belongs to another branch's receipt (HTTP 409).</summary>
    public const string ReceiptKeyOtherBranch = "RECEIPT_KEY_OTHER_BRANCH";
    /// <summary>This branch used up its receipt numbers for the year (params <c>branch</c>).</summary>
    public const string ReceiptSeriesFull = "RECEIPT_SERIES_FULL";
    /// <summary>The branch can't give receipts yet (params <c>branch</c>, <c>missing</c>).</summary>
    public const string ReceiptShopDetailsMissing = "RECEIPT_SHOP_DETAILS_MISSING";
    /// <summary>The receipt or opening balance was corrected before (HTTP 409).</summary>
    public const string ReceiptAlreadyCorrected = "RECEIPT_ALREADY_CORRECTED";
    /// <summary>More than the customer's credit (field <c>amount</c>, params <c>credit</c>).</summary>
    public const string PayBackTooMuch = "PAY_BACK_TOO_MUCH";

    // Old gold book (OldGold, migration 130, D22)
    /// <summary>A packet, weighing, reason or move of the old gold book changed or deleted (CFG01).</summary>
    public const string OldGoldAppendOnly = "OLD_GOLD_APPEND_ONLY";
    /// <summary>A weighing or its reason by a role that may not (CFG02).</summary>
    public const string OldGoldRoleNotAllowed = "OLD_GOLD_ROLE_NOT_ALLOWED";
    /// <summary>A packet weighed by the one who took it; only the OWNER may (CFG03).</summary>
    public const string OldGoldOwnPacket = "OLD_GOLD_OWN_PACKET";
    /// <summary>A weighing of a packet that went back to the customer (CFG04).</summary>
    public const string OldGoldReturned = "OLD_GOLD_RETURNED";
    /// <summary>A void of a bill whose packet is missing: there is nothing to give back (CFG05).</summary>
    public const string OldGoldVoidMissing = "OLD_GOLD_VOID_MISSING";
    /// <summary>A void by a cashier of a bill whose packet is in the safe (CFG06).</summary>
    public const string OldGoldVoidSafe = "OLD_GOLD_VOID_SAFE";
    /// <summary>A cashier weighing a packet that is in the safe already: somebody was first (CFG07).</summary>
    public const string OldGoldInSafe = "OLD_GOLD_IN_SAFE";
    /// <summary>This weighing has another reason already (HTTP 409).</summary>
    public const string OldGoldNoted = "OLD_GOLD_NOTED";
    /// <summary>A weighing of a packet that was sent out, melted, sold or used (CFG08).</summary>
    public const string OldGoldGone = "OLD_GOLD_GONE";
    /// <summary>A void of a bill whose packet is no longer in the shop (CFG09).</summary>
    public const string OldGoldVoidGone = "OLD_GOLD_VOID_GONE";
    /// <summary>Sending or using a packet that is not in the safe (CFG10).</summary>
    public const string OldGoldNotInSafe = "OLD_GOLD_NOT_IN_SAFE";
    /// <summary>A batch without packets, with two metals, another branch's packet, or a packet added later (CFG11).</summary>
    public const string OldGoldBatchInvalid = "OLD_GOLD_BATCH_INVALID";
    /// <summary>A second result for one batch (CFG12).</summary>
    public const string OldGoldBatchDone = "OLD_GOLD_BATCH_DONE";
    /// <summary>Gold and silver in one batch (field <c>lotIds</c>).</summary>
    public const string OldGoldOneMetal = "OLD_GOLD_ONE_METAL";
    /// <summary>The receiver is not an active party of this branch (field <c>partyId</c>).</summary>
    public const string OldGoldPartyInvalid = "OLD_GOLD_PARTY_INVALID";
    /// <summary>Taken out of the safe with another reason already (HTTP 409).</summary>
    public const string OldGoldAlreadyUsed = "OLD_GOLD_ALREADY_USED";

    // ---- purchases (D27, migration 132) ----
    /// <summary>UPDATE, DELETE or TRUNCATE of a purchase table (CFB01).</summary>
    public const string PurchaseAppendOnly = "PURCHASE_APPEND_ONLY";
    /// <summary>Purchases by a role other than OWNER, ADMIN, MANAGER (CFB02).</summary>
    public const string PurchaseRoleNotAllowed = "PURCHASE_ROLE_NOT_ALLOWED";
    /// <summary>The database refused a bill that the API's own checks let through (CFB03).</summary>
    public const string PurchaseBillInvalid = "PURCHASE_BILL_INVALID";
    /// <summary>More pieces or weight tagged than the bill's line has (CFB04).</summary>
    public const string PurchaseLineFull = "PURCHASE_LINE_FULL";
    /// <summary>The line is closed, or its bill cancelled (CFB05); also a second close with another reason.</summary>
    public const string PurchaseLineClosed = "PURCHASE_LINE_CLOSED";
    /// <summary>A cancel of a bill from which a piece was tagged (CFB06).</summary>
    public const string PurchaseHasTags = "PURCHASE_HAS_TAGS";
    /// <summary>A piece of another branch, category or purity than its line, or a changed link (CFB07).</summary>
    public const string PurchaseTagMismatch = "PURCHASE_TAG_MISMATCH";
    /// <summary>The supplier's bill number is stored for that financial year (CFB08; field <c>header.supplierBillNo</c>; param no: our number).</summary>
    public const string PurchaseBillExists = "PURCHASE_BILL_EXISTS";
    /// <summary>Somebody cancelled this bill already, with another reason (HTTP 409).</summary>
    public const string PurchaseCancelled = "PURCHASE_CANCELLED";
    public const string PurchaseNoLines = "PURCHASE_NO_LINES";
    /// <summary>The bill's date is after today (field <c>header.supplierBillDate</c>).</summary>
    public const string PurchaseDateFuture = "PURCHASE_DATE_FUTURE";
    /// <summary>A line's amount is not what its rate makes (param expected).</summary>
    public const string PurchaseAmountMismatch = "PURCHASE_AMOUNT_MISMATCH";
    /// <summary>The total typed from the paper is not what the lines make (params expected, difference).</summary>
    public const string PurchaseTotalMismatch = "PURCHASE_TOTAL_MISMATCH";
    /// <summary>Round-off above the limit (param max).</summary>
    public const string PurchaseRoundOff = "PURCHASE_ROUND_OFF";
    /// <summary>GST on the bill of a supplier without a GSTIN (field <c>totals.gstAmount</c>).</summary>
    public const string PurchaseGstNoGstin = "PURCHASE_GST_NO_GSTIN";
    /// <summary>The piece is heavier than what is left on the bill's line (field <c>header.grossWt</c>; param left).</summary>
    public const string PurchaseWeightOver = "PURCHASE_WEIGHT_OVER";

    // ---- supplier payments (D27 step 2, migration 134) ----
    /// <summary>The database refused a payment that the API's own checks let through (CFB09).</summary>
    public const string SupplierPaymentInvalid = "SUPPLIER_PAYMENT_INVALID";
    /// <summary>The supplier has a valid opening balance: take that one back first (CFB10).</summary>
    public const string SupplierOpeningExists = "SUPPLIER_OPENING_EXISTS";
    /// <summary>The supplier is not active: activate them first (CFB11).</summary>
    public const string SupplierInactive = "SUPPLIER_INACTIVE";
    /// <summary>The payment or opening balance was taken back before (CFB12).</summary>
    public const string SupplierAlreadyCorrected = "SUPPLIER_ALREADY_CORRECTED";
    /// <summary>More than is owed: confirm the advance (field <c>advance</c>, params <c>owed</c>, <c>extra</c>).</summary>
    public const string SupplierMoreThanOwed = "SUPPLIER_MORE_THAN_OWED";
    /// <summary>What is due on a named bill changed since it was shown (HTTP 409, params <c>bill</c>, <c>due</c>).</summary>
    public const string SupplierDueChanged = "SUPPLIER_DUE_CHANGED";
    /// <summary>The parts add up to more than the payment (field <c>bills</c>, params <c>amount</c>, <c>named</c>).</summary>
    public const string SupplierPartsTooMuch = "SUPPLIER_PARTS_TOO_MUCH";
    /// <summary>More than the day's cash limit to one supplier: confirm it (field <c>cashDayTotal</c>, params <c>limit</c>, <c>total</c>, <c>earlier</c>).</summary>
    public const string SupplierCashWarning = "SUPPLIER_CASH_WARNING";
    /// <summary>The date on a cheque is too old or too far ahead (field <c>chequeDate</c>, params <c>from</c>, <c>to</c>).</summary>
    public const string SupplierChequeDate = "SUPPLIER_CHEQUE_DATE";
    /// <summary>The save key belongs to another branch's payment (HTTP 409).</summary>
    public const string SupplierKeyOtherBranch = "SUPPLIER_KEY_OTHER_BRANCH";
    /// <summary>A supplier whose account is not settled can't be deactivated or lose the supplier flag. Without the amount: a cashier edits parties too.</summary>
    public const string SupplierNotSettled = "SUPPLIER_NOT_SETTLED";

    // ---- returns to suppliers, their credit notes, money back (D27 step 3, migration 135) ----
    /// <summary>The database refused a return that the API's own checks let through (CFB13).</summary>
    public const string SupplierReturnInvalid = "SUPPLIER_RETURN_INVALID";
    /// <summary>More untagged pieces than the bill line has left, or heavier than all of them (CFB14; params <c>pieces</c>, <c>weight</c>).</summary>
    public const string SupplierReturnNoPieces = "SUPPLIER_RETURN_NO_PIECES";
    /// <summary>A piece's share of its bill is not what the screen showed (CFB15).</summary>
    public const string SupplierShareChanged = "SUPPLIER_SHARE_CHANGED";
    /// <summary>A line needs a reason: another weight, less money, or never received (CFB16; field <c>lines[i].reason</c>).</summary>
    public const string SupplierReturnReason = "SUPPLIER_RETURN_REASON";
    /// <summary>The return has a valid credit note: withdraw that one first (CFB17).</summary>
    public const string CreditNoteExists = "CREDIT_NOTE_EXISTS";
    /// <summary>More than the advance the supplier holds (CFB18; field <c>amount</c>, param <c>advance</c>).</summary>
    public const string MoneyBackTooMuch = "MONEY_BACK_TOO_MUCH";
    /// <summary>Section 186: cash from one person in one day, as a customer or a supplier (params <c>limit</c>, <c>earlier</c>, <c>cash</c>).</summary>
    public const string MoneyBackCashLimit = "MONEY_BACK_CASH_LIMIT";
    /// <summary>More than the share (fields <c>lines[i].goods</c>, <c>lines[i].gst</c>; param <c>most</c>).</summary>
    public const string ReturnAboveShare = "RETURN_ABOVE_SHARE";
    /// <summary>A return worth nothing.</summary>
    public const string ReturnNothing = "RETURN_NOTHING";
    /// <summary>Why a scanned piece can't go back (param <c>no</c>): unknown here, sold, removed, gone already, whose it is, whose bill.</summary>
    public const string ReturnTagUnknown = "RETURN_TAG_UNKNOWN";
    public const string ReturnTagSold = "RETURN_TAG_SOLD";
    public const string ReturnTagRemoved = "RETURN_TAG_REMOVED";
    /// <summary>Param <c>doc</c>: the return it left with.</summary>
    public const string ReturnTagSentBack = "RETURN_TAG_SENT_BACK";
    public const string ReturnTagNoSupplier = "RETURN_TAG_NO_SUPPLIER";
    /// <summary>Param <c>supplier</c>.</summary>
    public const string ReturnTagOtherSupplier = "RETURN_TAG_OTHER_SUPPLIER";
    public const string ReturnTagOtherBranchBill = "RETURN_TAG_OTHER_BRANCH_BILL";
    /// <summary>Edited since it was scanned (D4).</summary>
    public const string ReturnTagChanged = "RETURN_TAG_CHANGED";
    /// <summary>Taking a return back: a HUID of it is in stock under another tag (params <c>huid</c>, <c>tagNo</c>).</summary>
    public const string ReturnHuidInStock = "RETURN_HUID_IN_STOCK";
    /// <summary>The same in another branch, whose tag number is not told (D2).</summary>
    public const string ReturnHuidInStockOtherBranch = "RETURN_HUID_IN_STOCK_OTHER_BRANCH";
    /// <summary>A credit note needs its number and date, a written confirmation one of the two.</summary>
    public const string CreditNotePaper = "CREDIT_NOTE_PAPER";
    /// <summary>A bill with valid returns can't be cancelled: it would be credited twice.</summary>
    public const string PurchaseHasReturns = "PURCHASE_HAS_RETURNS";
}
