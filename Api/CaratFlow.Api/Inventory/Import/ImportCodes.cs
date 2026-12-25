namespace CaratFlow.Api.Inventory.Import;

/// <summary>
/// Message codes of a stock import's problems and warnings (D25). They stand in the answer's list with their text, never in
/// an error response, so they live here; the ones that ARE thrown are in <c>MessageCodes</c>. Seed 053 has every text.
/// </summary>
public static class ImportCodes
{
    // The file
    public const string TooBig = "STOCK_IMPORT_TOO_BIG";
    public const string TooManyRows = "STOCK_IMPORT_TOO_MANY_ROWS";
    public const string IsExcel = "STOCK_IMPORT_IS_EXCEL";
    public const string NotUtf8 = "STOCK_IMPORT_NOT_UTF8";
    public const string Empty = "STOCK_IMPORT_EMPTY";
    public const string NoSeparator = "STOCK_IMPORT_NO_SEPARATOR";
    public const string OpenQuote = "STOCK_IMPORT_OPEN_QUOTE";
    public const string StrayQuote = "STOCK_IMPORT_STRAY_QUOTE";
    public const string ColumnUnknown = "STOCK_IMPORT_COLUMN_UNKNOWN";
    public const string ColumnTwice = "STOCK_IMPORT_COLUMN_TWICE";
    public const string ColumnMissing = "STOCK_IMPORT_COLUMN_MISSING";
    public const string CostNotAllowed = "STOCK_IMPORT_COST_NOT_ALLOWED";
    public const string TooManyCells = "STOCK_IMPORT_TOO_MANY_CELLS";
    // A cell
    public const string LettersLost = "STOCK_IMPORT_LETTERS_LOST";
    public const string ControlCharacter = "STOCK_IMPORT_CONTROL_CHARACTER";
    public const string ExcelChanged = "STOCK_IMPORT_EXCEL_CHANGED";
    public const string NumberComma = "STOCK_IMPORT_NUMBER_COMMA";
    public const string NumberInvalid = "STOCK_IMPORT_NUMBER_INVALID";
    public const string DateInvalid = "STOCK_IMPORT_DATE_INVALID";
    public const string DateMonthFirst = "STOCK_IMPORT_DATE_MONTH_FIRST";
    public const string DateFuture = "STOCK_IMPORT_DATE_FUTURE";
    public const string TagNoInvalid = "STOCK_IMPORT_TAG_NO_INVALID";
    public const string TagNoTest = "STOCK_IMPORT_TAG_NO_TEST";
    public const string TagNoTooLarge = "STOCK_IMPORT_TAG_NO_TOO_LARGE";
    public const string TagNoUsed = "STOCK_IMPORT_TAG_NO_USED";
    public const string Twice = "STOCK_IMPORT_TWICE";
    public const string MakingUnknown = "STOCK_IMPORT_MAKING_UNKNOWN";
    public const string UnitUnknown = "STOCK_IMPORT_UNIT_UNKNOWN";
    // The tag screen's rules in the words of a file ("Pick an active category" helps nobody here)
    public const string CategoryUnknown = "STOCK_IMPORT_CATEGORY_UNKNOWN";
    public const string CategoryAmbiguous = "STOCK_IMPORT_CATEGORY_AMBIGUOUS";
    public const string PurityUnknown = "STOCK_IMPORT_PURITY_UNKNOWN";
    public const string StoneTypeUnknown = "STOCK_IMPORT_STONE_TYPE_UNKNOWN";
    public const string SupplierUnknown = "STOCK_IMPORT_SUPPLIER_UNKNOWN";
    public const string WeightDiffers = "STOCK_IMPORT_WEIGHT_DIFFERS";
    // Warnings
    public const string WarnJump = "STOCK_IMPORT_WARN_JUMP";
    public const string WarnMoreJumps = "STOCK_IMPORT_WARN_MORE_JUMPS";
    public const string WarnZerosLost = "STOCK_IMPORT_WARN_ZEROS_LOST";
    public const string WarnNoHuid = "STOCK_IMPORT_WARN_NO_HUID";
    public const string WarnNoPrice = "STOCK_IMPORT_WARN_NO_PRICE";
    public const string WarnMakingDefault = "STOCK_IMPORT_WARN_MAKING_DEFAULT";
    public const string WarnNoDate = "STOCK_IMPORT_WARN_NO_DATE";
    public const string WarnLookalike = "STOCK_IMPORT_WARN_LOOKALIKE";
}
