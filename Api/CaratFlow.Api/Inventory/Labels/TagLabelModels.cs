namespace CaratFlow.Api.Inventory.Labels;

/// <summary>Which labels to print: every in-stock piece of this branch that matches the stock list's filters.</summary>
/// <param name="Query">
/// The stock list's own query. Only its filters count: labels always come in tag number order, so that after a paper jam a
/// range of numbers is exactly the labels that are missing.
/// </param>
/// <param name="Reprints">False: only pieces that have no label yet. True: the others too (a conscious choice on the screen).</param>
public sealed record TagLabelCheckRequest(Common.Data.GridQueryRequest? Query, bool Reprints);

/// <param name="Without">In-stock pieces without a label yet. <paramref name="With"/>: those that have one.</param>
/// <param name="NotInStock">Matching pieces that are sold or removed: never printed.</param>
/// <param name="Items">What one print takes, by tag number; at most <see cref="TagLabelService.MaxLabels"/>.</param>
/// <param name="FirstTagNo">The first and last of <paramref name="Items"/>: shown after the print, also when its answer got lost.</param>
public sealed record TagLabelCheck(
    int Without, int With, int NotInStock, int Max, IReadOnlyList<TagLabelItem> Items, string? FirstTagNo, string? LastTagNo);

/// <param name="PrintedBefore">
/// How many labels the person was told about. When the server knows another number, someone printed meanwhile and nothing is
/// printed: a second label is always a conscious one.
/// </param>
public sealed record TagLabelItem(long TagId, int PrintedBefore);

public sealed record TagLabelPrintRequest(IReadOnlyList<TagLabelItem>? Items);

/// <summary>What one label says. There is no field for cost, supplier, making or price, so none can ever get onto a label.</summary>
public sealed record TagLabelDto(
    long TagId, string TagNo, string PurityCode, decimal GrossWt, decimal StoneWt, decimal NetWt, IReadOnlyList<string> Huids, int CopyNo);

/// <param name="PrintedAt">The time and name for the history on the tag page.</param>
public sealed record TagLabelPrintResponse(
    IReadOnlyList<TagLabelDto> Labels, TagLabelFormat Format, string ShopName, DateTimeOffset PrintedAt, string PrintedBy);

/// <summary>One printed label of a piece, on the tag page. Means "print opened": the browser can't tell whether paper came out.</summary>
public sealed record TagLabelCopy(int CopyNo, DateTimeOffset PrintedAt, string PrintedBy);

/// <summary>A printable part of the label, in millimetres from the label's top left corner.</summary>
public sealed record LabelPart(decimal X, decimal Y, decimal W, decimal H);

/// <param name="GapMm">Between two labels on the roll. Only a reminder for the printer driver: the page is the label alone.</param>
/// <param name="Part2Turned">Part 2 is printed upside down, for a tag that folds over its long edge.</param>
public sealed record TagLabelFormat(
    string Preset, decimal WidthMm, decimal HeightMm, decimal GapMm, LabelPart Part1, LabelPart Part2, bool Part2Turned);

/// <param name="ShopName">The short name typed for the label; null: the branch's name is used.</param>
/// <param name="RowVersion">0: never saved, this is the default.</param>
public sealed record TagLabelSettingsDto(
    TagLabelFormat Format, string? ShopName, string BranchName, IReadOnlyList<TagLabelFormat> Presets, int RowVersion);

public sealed record TagLabelSettingsRequest(TagLabelFormat? Format, string? ShopName, int RowVersion);

/// <summary>
/// The three ready-made sizes. Label size and total printable width are what Indian sellers list (for 100 x 15 the printable
/// width is an ASSUMPTION); where the fold and the tail are is assumed for all three. To be checked on a real roll.
/// </summary>
public static class LabelPresets
{
    public const string Own = "OWN";

    public static readonly IReadOnlyList<TagLabelFormat> All =
    [
        Dumbbell("100X15", 100m, 15m, 30m),
        Dumbbell("81X12", 81m, 12m, 27.5m),
        Dumbbell("66X10", 66m, 10m, 20m),
    ];

    /// <summary>What a branch prints on until it saves its own settings.</summary>
    public static TagLabelFormat Default => All[1];

    private static TagLabelFormat Dumbbell(string preset, decimal width, decimal height, decimal part) =>
        new(preset, width, height, 3m, new LabelPart(0, 0, part, height), new LabelPart(part, 0, part, height), false);
}
