namespace CaratFlow.Api.Common.Data;

/// <summary>
/// Marks an entity whose table holds documents that become append-only once posted (D6).
/// <see cref="BaseRepository{TEntity,TKey}"/> then refuses to update or delete a row whose STORED status
/// is POSTED or VOID; it never trusts the status the client sent. The table must also carry the database
/// guard: <c>CALL core.attach_posted_guard('schema.table')</c> (script 103), so raw SQL is refused too.
/// <para>Header contract: <c>id</c>, <c>status</c>, <c>void_reason</c>, <c>voided_at</c>, <c>voided_by</c>.</para>
/// <para>
/// Line tables are protected by the database guard (attached with the parent table and FK column); their
/// repositories should check the header the same way before saving lines.
/// </para>
/// </summary>
public interface IPostedDocument : IHasRowVersion;

/// <summary>Values of a document header's <c>status</c> column.</summary>
public static class DocumentStatus
{
    public const string Draft = "DRAFT";
    public const string Posted = "POSTED";
    public const string Void = "VOID";
}
