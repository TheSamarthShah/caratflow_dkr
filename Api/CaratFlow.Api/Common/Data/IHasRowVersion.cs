namespace CaratFlow.Api.Common.Data;

/// <summary>
/// Implemented by entities whose table has the audit trigger (updated_at set to NOW() on every UPDATE).
/// The value is used as an optimistic-concurrency token by <see cref="BaseRepository{TEntity,TKey}"/>.
/// <para>
/// Nullable on purpose: if a client forgets to send it, System.Text.Json leaves it null
/// instead of silently using DateTimeOffset.MinValue, which would always "conflict".
/// </para>
/// </summary>
public interface IHasRowVersion
{
    DateTimeOffset? UpdatedAt { get; }
}
