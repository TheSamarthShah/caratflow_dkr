using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Core.Lookup;

/// <summary>
/// One server-registered lookup (docs/cf-ui-design.md §6b). The client names it by <see cref="Id"/>
/// ('party.customer') and sends only text, params and paging. Every SQL piece below is a constant
/// written in C#: the client can never choose a table or column, so it can't read core.users or
/// another branch's rows through a lookup.
/// </summary>
/// <param name="Id">Lookup id the UI's <c>LookupDef.id</c> uses.</param>
/// <param name="From">FROM clause with alias, e.g. <c>core.parties p</c>.</param>
/// <param name="Columns">Returned columns: UI field name ← SQL expression. Also the lookup dialog's columns.</param>
/// <param name="ValueField">The field whose value is stored (must be one of <paramref name="Columns"/>).</param>
/// <param name="ValueType">How resolve() reads the stored values it is asked about.</param>
/// <param name="SearchFields">Fields matched with "contains" while typing.</param>
/// <param name="ExactFields">Fields matched exactly on Enter (code, phone, barcode): the fast path.</param>
/// <param name="OrderBy">Server-owned ORDER BY for search results (a unique column last).</param>
/// <param name="BaseWhere">Always applied (search AND resolve), e.g. <c>p.is_customer</c>.</param>
/// <param name="ActiveColumn">Search shows active rows only; resolve still finds an inactive one, so an
/// old record keeps showing its party's name after that party is deactivated.</param>
/// <param name="BranchColumn">Branch isolation (D2): rows of the current branch, or shared (NULL).</param>
/// <param name="Params">Dependent values the client may send ('metalType'), each compared for equality.</param>
public sealed record LookupDefinition(
    string Id,
    string From,
    IReadOnlyList<LookupColumnDef> Columns,
    string ValueField,
    GridColumnType ValueType,
    IReadOnlyList<string> SearchFields,
    IReadOnlyList<string> ExactFields,
    string OrderBy,
    string? BaseWhere = null,
    string? ActiveColumn = null,
    string? BranchColumn = null,
    IReadOnlyDictionary<string, LookupParamDef>? Params = null);

/// <param name="Label">Text key for the dialog's column header.</param>
/// <param name="Type">UI field type for formatting ('text', 'number', …).</param>
public sealed record LookupColumnDef(string Field, string Sql, string Label, string Type = "text", int? Width = null);

/// <param name="Required">An empty required param blocks the search (the UI shows a hint instead).</param>
public sealed record LookupParamDef(string Sql, GridColumnType Type, bool Required = false);

/// <summary>A feature's lookups. Every <c>[Singleton]</c> implementation is collected by <see cref="LookupRegistry"/>.</summary>
public interface ILookupProvider
{
    IEnumerable<LookupDefinition> Lookups { get; }
}
