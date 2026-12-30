namespace CaratFlow.Api.Inventory.Counts;

/// <summary>Values of <c>inventory.stock_count.status</c>.</summary>
public static class StockCountStatus
{
    public const string Open = "OPEN";
    public const string Closed = "CLOSED";
    public const string Cancelled = "CANCELLED";
}

/// <summary>Values of <c>inventory.stock_count_piece.outcome</c>. Expected = FOUND + MISSING.</summary>
public static class CountOutcome
{
    /// <summary>In stock and scanned.</summary>
    public const string Found = "FOUND";
    /// <summary>In stock since the start, never moved, not scanned.</summary>
    public const string Missing = "MISSING";
    /// <summary>In stock, but it arrived or moved during the count, and nobody scanned it.</summary>
    public const string ToCheck = "TO_CHECK";
    /// <summary>In stock at the start (or scanned while it was), gone from stock at the end: sold, removed, back to the supplier, moved out.</summary>
    public const string Left = "LEFT";
    /// <summary>Scanned, but it does not belong here: sold, removed, back to the supplier, another branch, another category, unknown.</summary>
    public const string Unexpected = "UNEXPECTED";
}

/// <summary>
/// The SQL that decides what a stock count expected (D20). In one place, because the start list, the closing and the live
/// view must all mean the same thing. Parameters everywhere: <c>@Count</c>, <c>@Branch</c>.
/// </summary>
public static class StockCountSql
{
    /// <summary>
    /// THE definition of a tag's latest movement, for a <c>LEFT JOIN LATERAL</c> on a tag <c>t</c>. The start list stores its
    /// id, closing compares it: another id = the piece moved during the count.
    /// <list type="bullet">
    /// <item>ADJUST is left out: a corrected weight moves nothing, so such a piece can still be missing;</item>
    /// <item>only movements of THIS branch: what another branch did with a piece we sent there is not ours to show;</item>
    /// <item>by id, not by time: one tag's movements are written under its row lock, so their ids are in commit order,
    /// while <c>created_at</c> is when the transaction began.</item>
    /// </list>
    /// </summary>
    public const string LatestMovement = """
        SELECT m.id, m.movement_type, m.created_at, m.gross_wt, m.net_wt, m.fine_wt, m.ref_doc_type, m.ref_doc_id
        FROM inventory.stock_movement m
        WHERE m.tag_id = t.id AND m.movement_type <> 'ADJUST' AND (m.from_branch_id = @Branch OR m.to_branch_id = @Branch)
        ORDER BY m.id DESC LIMIT 1
        """;

    /// <summary>The start of a count: every piece in stock now, with its latest movement. One statement = one snapshot.</summary>
    public const string InsertStart = $"""
        INSERT INTO inventory.stock_count_start (count_id, tag_id, last_movement_id)
        SELECT c.id, t.id, mv.id
        FROM inventory.stock_count c
        JOIN inventory.tag t ON t.branch_id = c.branch_id AND t.status = 'IN_STOCK'
                            AND (c.category_id IS NULL OR t.category_id = c.category_id)
        LEFT JOIN LATERAL ({LatestMovement}) mv ON TRUE
        WHERE c.id = @Count AND c.branch_id = @Branch
        """;

    /// <summary>
    /// One scan with its answer as things are right now. The tag is found by <c>tag_no = code</c>, which uses its unique
    /// index; <c>upper(tag_no)</c> would read every tag. A category changed after the start does not matter: the start list
    /// wins, here as at closing. <c>ON CONFLICT DO NOTHING</c> waits for a scan of the same code or key that is being saved.
    /// </summary>
    public const string InsertScan = """
        INSERT INTO inventory.stock_count_scan (count_id, scan_key, code_read, code, tag_id, answer, is_repeat, typed, read_at)
        SELECT c.id, @ScanKey, @CodeRead, @Code, t.id,
               CASE WHEN t.id IS NULL THEN 'UNKNOWN'
                    WHEN t.branch_id <> c.branch_id THEN 'OTHER_BRANCH'
                    WHEN t.status = 'SOLD' THEN 'SOLD'
                    WHEN t.status = 'REMOVED' THEN 'REMOVED'
                    WHEN t.status = 'SENT_BACK' THEN 'SENT_BACK'
                    WHEN c.category_id <> t.category_id
                         AND NOT EXISTS (SELECT 1 FROM inventory.stock_count_start st WHERE st.count_id = c.id AND st.tag_id = t.id)
                         THEN 'OTHER_CATEGORY'
                    ELSE 'FOUND' END,
               @Repeat, @Typed, GREATEST(clock_timestamp() - @WaitedMs * INTERVAL '1 millisecond', c.started_at)
        FROM inventory.stock_count c LEFT JOIN inventory.tag t ON t.tag_no = @Code
        WHERE c.id = @Count
        ON CONFLICT DO NOTHING
        """;

    /// <summary>The columns of <see cref="Result"/>, as in <c>inventory.stock_count_piece</c>.</summary>
    public const string ResultColumns =
        "code, outcome, why, in_start, moved, tag_id, category_name, purity_code, gross_wt, net_wt, fine_wt, " +
        "last_movement_id, scanned_at, scanned_by, typed, label_prints, label_last_at, label_last_by";

    /// <summary>
    /// The result of a count as things are NOW, one row per piece or unknown code: worked out from the pieces, never from
    /// the answers the screen gave. A piece answered "sold" and voided later is in stock and scanned, so it is found.
    /// Closing stores these rows; the live view only reads them.
    /// <para>Steps: which tags matter (<c>ids</c>) → the facts about each (<c>f</c>) → the outcome.</para>
    /// </summary>
    public const string Result = $"""
        WITH c AS (
            SELECT id, branch_id, category_id, started_at FROM inventory.stock_count WHERE id = @Count AND branch_id = @Branch
        ), seen AS (
            SELECT s.code, min(s.read_at) AS read_at,
                   max(s.created_by) FILTER (WHERE NOT s.is_repeat) AS scanned_by,
                   -- "typed" only when NO scan of it, by anyone, came from a scanner.
                   bool_and(s.typed) AS typed,
                   -- One scan saw it in stock, so it did not leave before it was scanned.
                   bool_or(s.answer IN ('FOUND', 'OTHER_CATEGORY')) AS seen_in_stock
            FROM inventory.stock_count_scan s WHERE s.count_id = @Count GROUP BY s.code
        ), ids AS (
            SELECT tag_id AS id FROM inventory.stock_count_start WHERE count_id = @Count
            UNION
            SELECT t.id FROM c JOIN inventory.tag t ON t.branch_id = c.branch_id AND t.status = 'IN_STOCK'
                                                   AND (c.category_id IS NULL OR t.category_id = c.category_id)
            UNION
            SELECT t.id FROM seen JOIN inventory.tag t ON t.tag_no = seen.code
        ), f AS (
            SELECT t.id, t.tag_no, t.status, t.branch_id = c.branch_id AS ours, c.category_id IS NOT NULL AS one_category,
                   t.branch_id = c.branch_id AND t.status = 'IN_STOCK' AS here,
                   c.category_id IS NULL OR t.category_id = c.category_id OR st.tag_id IS NOT NULL AS in_scope,
                   st.tag_id IS NOT NULL AS in_start,
                   st.tag_id IS NULL OR mv.id IS DISTINCT FROM st.last_movement_id AS moved,
                   seen.code IS NOT NULL AS scanned,
                   -- Seen in stock, or read (perhaps on a PC without a connection) before it left.
                   COALESCE(seen.seen_in_stock OR seen.read_at < mv.created_at, FALSE) AS scanned_before_leaving,
                   seen.read_at, seen.scanned_by, COALESCE(seen.typed, FALSE) AS typed,
                   cat.name AS category_name, p.code AS purity_code, t.gross_wt, t.net_wt, t.fine_wt,
                   mv.id AS mv_id, mv.movement_type AS mv_type, mv.created_at AS mv_at, c.started_at,
                   mv.gross_wt AS mv_gross, mv.net_wt AS mv_net, mv.fine_wt AS mv_fine
            FROM ids JOIN inventory.tag t ON t.id = ids.id CROSS JOIN c
            JOIN inventory.item_category cat ON cat.id = t.category_id
            JOIN core.metal_purities p ON p.id = t.purity_id
            LEFT JOIN inventory.stock_count_start st ON st.count_id = c.id AND st.tag_id = t.id
            LEFT JOIN seen ON seen.code = t.tag_no
            LEFT JOIN LATERAL ({LatestMovement}) mv ON TRUE
        ), o AS (
            SELECT f.*, CASE
                WHEN here AND in_scope AND scanned THEN 'FOUND'
                WHEN here AND in_scope AND moved THEN 'TO_CHECK'
                WHEN here AND in_scope THEN 'MISSING'
                WHEN here THEN 'UNEXPECTED'                                     -- scanned, of another category
                WHEN scanned AND NOT scanned_before_leaving THEN 'UNEXPECTED'
                ELSE 'LEFT' END AS outcome
            FROM f
        ), w AS (
            SELECT o.*, CASE outcome
                WHEN 'TO_CHECK' THEN CASE
                    -- In stock before the count and nothing moved: only its category can have brought it in.
                    WHEN one_category AND NOT in_start AND (mv_at IS NULL OR mv_at < started_at) THEN 'CATEGORY'
                    WHEN mv_type = 'TRANSFER' THEN 'MOVED_IN'
                    WHEN mv_type IN ('SALE_VOID', 'BACK_VOID') THEN mv_type
                    ELSE 'ENTRY' END
                WHEN 'LEFT' THEN CASE mv_type WHEN 'SALE' THEN 'SOLD' WHEN 'REMOVE' THEN 'REMOVED' WHEN 'SENT_BACK' THEN 'SENT_BACK' ELSE 'MOVED_OUT' END
                WHEN 'UNEXPECTED' THEN CASE WHEN NOT ours THEN 'OTHER_BRANCH' WHEN here THEN 'OTHER_CATEGORY' ELSE status END
                END AS why
            FROM o
        )
        SELECT tag_no AS code, outcome, why, in_start, moved,
               -- Another branch's piece: only the code that was read (D16).
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL ELSE id END AS tag_id,
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL ELSE category_name END AS category_name,
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL ELSE purity_code END AS purity_code,
               -- A piece that left: its weight when it left, not what another branch made of it since.
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL WHEN outcome = 'LEFT' THEN COALESCE(mv_gross, gross_wt) ELSE gross_wt END AS gross_wt,
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL WHEN outcome = 'LEFT' THEN COALESCE(mv_net, net_wt) ELSE net_wt END AS net_wt,
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL WHEN outcome = 'LEFT' THEN COALESCE(mv_fine, fine_wt) ELSE fine_wt END AS fine_wt,
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL ELSE mv_id END AS last_movement_id,
               read_at AS scanned_at, scanned_by, typed,
               -- Labels printed so far (D26). Closing stores the numbers, so a print made later changes no ended count.
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL ELSE COALESCE(lp.copy_no, 0) END AS label_prints,
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL ELSE lp.printed_at END AS label_last_at,
               CASE WHEN why = 'OTHER_BRANCH' THEN NULL ELSE lp.printed_by END AS label_last_by
        FROM w
        -- The last print by copy number, which is also how many there were.
        LEFT JOIN LATERAL (SELECT p.copy_no, p.printed_at, p.printed_by FROM inventory.tag_label_print p
                           WHERE p.tag_id = w.id ORDER BY p.copy_no DESC LIMIT 1) lp ON TRUE
        UNION ALL
        SELECT seen.code, 'UNEXPECTED', 'UNKNOWN', FALSE, FALSE, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
               seen.read_at, seen.scanned_by, seen.typed, NULL, NULL, NULL
        FROM seen CROSS JOIN c WHERE NOT EXISTS (SELECT 1 FROM inventory.tag t WHERE t.tag_no = seen.code)
        """;

    /// <summary>Closing (or cancelling): stores <see cref="Result"/>.</summary>
    public const string InsertResult = $"""
        INSERT INTO inventory.stock_count_piece (count_id, {ResultColumns})
        SELECT @Count, {ResultColumns} FROM ({Result}) r
        """;

    /// <summary>The stored result, with the same columns as <see cref="Result"/>.</summary>
    public const string Stored = $"SELECT {ResultColumns} FROM inventory.stock_count_piece WHERE count_id = @Count";
}
