using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Inventory.Import;

/// <summary>What the page needs before a file is chosen: the columns (for the template) and the shop's own codes.</summary>
public sealed record StockImportSetup(
    IReadOnlyList<string> Columns, IReadOnlyList<string> Required, int MaxBytes, int MaxRows,
    IReadOnlyList<ImportCode> Categories, IReadOnlyList<ImportCode> Purities, IReadOnlyList<ImportCode> StoneTypes);

public sealed record ImportCode(string Code, string Name, string? MetalType);

/// <summary>One line of the problem list. <c>Row</c> as Excel counts; null: the whole file. <c>Value</c>: as it stands in the file, cut.</summary>
public sealed record StockImportProblem(int? Row, string? Column, string? Value, string Code, string Text);

/// <summary>Something to look at that does not stop the import. <c>Important</c>: a counter jump (D25).</summary>
public sealed record StockImportWarning(string Code, string Text, bool Important);

public sealed record StockImportTotal(string PurityCode, string MetalType, int Pieces, decimal GrossWt, decimal NetWt, decimal FineWt);

/// <summary>After the import, our own numbers of this prefix go on from here.</summary>
public sealed record StockImportNumber(string Prefix, string Next);

/// <summary>
/// What a check found. Nothing was written. <c>Fingerprint</c> is there only when nothing stands in the way, and stands for
/// every row as it was understood; the import sends it back.
/// </summary>
/// <param name="ProblemCount">All of them; <c>Problems</c> holds the first <see cref="StockImportService.MaxProblems"/>.</param>
/// <param name="BadRows">Rows with a problem. They are not in <c>ByPurity</c>.</param>
public sealed record StockImportCheck(
    int Rows, int EmptyRows, int BadRows, int ProblemCount, IReadOnlyList<StockImportProblem> Problems,
    IReadOnlyList<StockImportWarning> Warnings, IReadOnlyList<StockImportTotal> ByPurity, IReadOnlyList<StockImportNumber> Numbers,
    DateOnly? OldestDate, DateOnly? NewestDate, string? Fingerprint);

/// <summary><c>AlreadyDone</c>: this very request was answered before; nothing was written now.</summary>
public sealed record StockImportResult(long Id, int Pieces, IReadOnlyList<StockImportTotal> ByPurity, bool AlreadyDone);

public sealed record StockImportListItem(long Id, string FileName, int Pieces, DateTimeOffset CreatedAt, string CreatedBy);

/// <summary>A piece an import brought in, with its weights THEN (from its ENTRY movement) and its status now.
/// <c>Status</c> OTHER_BRANCH: moved away since; then <c>TagId</c> is null, because this branch can't open it (D2).</summary>
public sealed record StockImportPiece(
    long? TagId, string TagNo, string CategoryName, string PurityCode, decimal GrossWt, decimal NetWt, decimal FineWt, string Status);

public sealed record StockImportListRequest(IReadOnlyList<GridSort>? Sort, GridPage? Page);
