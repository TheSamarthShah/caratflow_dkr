namespace CaratFlow.Api.Common.Data;

/// <summary>Result of a master save: what the form needs to stay open and save again (D4).</summary>
public sealed record MasterSaveResponse<TKey>(IReadOnlyList<TKey> InsertedKeys, IReadOnlyDictionary<string, int> RowVersions);
