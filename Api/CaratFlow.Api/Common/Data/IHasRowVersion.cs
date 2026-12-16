namespace CaratFlow.Api.Common.Data;

/// <summary>
/// Implemented by entities whose table has the audit trigger, which sets <c>row_version</c> to 1 on
/// INSERT and increments it on every UPDATE (D4). <see cref="BaseRepository{TEntity,TKey}"/> uses it as
/// the optimistic-concurrency token. The client sends back the value it loaded, unchanged.
/// <para>
/// Nullable on purpose: if a client forgets to send it, System.Text.Json leaves it null and the save
/// fails loudly, instead of silently using 0, which would always "conflict".
/// </para>
/// </summary>
public interface IHasRowVersion
{
    int? RowVersion { get; }
}
