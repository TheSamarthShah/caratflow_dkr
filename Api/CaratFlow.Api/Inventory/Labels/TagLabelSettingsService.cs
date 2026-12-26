using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Validation;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Inventory.Labels;

/// <summary>
/// The branch's label: size, printable parts, short shop name (D26). They belong to the shop, because they follow the roll it
/// buys. The printer's dpi and the small shift belong to one PC and stay in its browser.
/// </summary>
[Scoped]
public sealed class TagLabelSettingsService(IClientDb db, TransactionRunner transactions, IClientContext context)
{
    public async Task<TagLabelSettingsDto> GetAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await ReadAsync(conn, null, ct);
    }

    public async Task<TagLabelSettingsDto> ReadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var row = await conn.QuerySingleAsync<Row>(new CommandDefinition("""
            SELECT b.name AS branch_name, s.* FROM core.branches b LEFT JOIN inventory.tag_label_setting s ON s.branch_id = b.id WHERE b.id = @b
            """, new { b = context.BranchId }, tx, cancellationToken: ct));
        var format = row.Preset is null ? LabelPresets.Default : new TagLabelFormat(row.Preset, row.WidthMm, row.HeightMm, row.GapMm,
            new LabelPart(row.Part1X, row.Part1Y, row.Part1W, row.Part1H), new LabelPart(row.Part2X, row.Part2Y, row.Part2W, row.Part2H), row.Part2Turned);
        return new TagLabelSettingsDto(format, row.ShopName, row.BranchName, LabelPresets.All, row.RowVersion);
    }

    public Task<TagLabelSettingsDto> SaveAsync(TagLabelSettingsRequest r, CancellationToken ct) => transactions.ExecuteAsync(async (scope, token) =>
    {
        var name = FieldErrors.Clean(r.ShopName);
        var errors = new FieldErrors();
        errors.MaxLength("shopName", name, 24);
        if (r.Format is not { Part1: not null, Part2: not null } f) { AppErrors.Validation(MessageCodes.FieldRequired, field: "preset"); return default!; }

        if (f.Preset != LabelPresets.Own)
        {
            // A ready-made size is ours: whatever numbers came with it are not used. Only the gap follows the roll.
            var preset = LabelPresets.All.FirstOrDefault(p => p.Preset == f.Preset);
            if (preset is null) { AppErrors.Validation(MessageCodes.ValidationError, field: "preset"); return default!; }
            f = preset with { GapMm = f.GapMm, Part2Turned = f.Part2Turned };
        }
        Range("gapMm", f.GapMm, 0, 20);
        Range("widthMm", f.WidthMm, 20, 120);
        Range("heightMm", f.HeightMm, 8, 80);
        // The smallest parts that still hold the code with a tag number, and the weights.
        Part("part1", f.Part1, 18);
        Part("part2", f.Part2, 12);
        if (!errors.Any && f.Part1.X < f.Part2.X + f.Part2.W && f.Part2.X < f.Part1.X + f.Part1.W
                        && f.Part1.Y < f.Part2.Y + f.Part2.H && f.Part2.Y < f.Part1.Y + f.Part1.H)
            errors.Add(MessageCodes.LabelPartOutside, "part2X");
        errors.ThrowIfAny();

        // One statement for the first save and every later one; a wrong version updates nothing and returns nothing.
        var version = await scope.Connection.ExecuteScalarAsync<int?>(new CommandDefinition("""
            INSERT INTO inventory.tag_label_setting AS s (branch_id, preset, width_mm, height_mm, gap_mm, part1_x, part1_y, part1_w, part1_h,
                                                          part2_x, part2_y, part2_w, part2_h, part2_turned, shop_name)
            SELECT @b, @Preset, @WidthMm, @HeightMm, @GapMm, @x1, @y1, @w1, @h1, @x2, @y2, @w2, @h2, @Part2Turned, @name
            WHERE @RowVersion = 0 OR EXISTS (SELECT 1 FROM inventory.tag_label_setting WHERE branch_id = @b)
            ON CONFLICT (branch_id) DO UPDATE SET
                preset = EXCLUDED.preset, width_mm = EXCLUDED.width_mm, height_mm = EXCLUDED.height_mm, gap_mm = EXCLUDED.gap_mm,
                part1_x = EXCLUDED.part1_x, part1_y = EXCLUDED.part1_y, part1_w = EXCLUDED.part1_w, part1_h = EXCLUDED.part1_h,
                part2_x = EXCLUDED.part2_x, part2_y = EXCLUDED.part2_y, part2_w = EXCLUDED.part2_w, part2_h = EXCLUDED.part2_h,
                part2_turned = EXCLUDED.part2_turned, shop_name = EXCLUDED.shop_name
            WHERE s.row_version = @RowVersion
            RETURNING row_version
            """, new
        {
            b = context.BranchId, f.Preset, f.WidthMm, f.HeightMm, f.GapMm, f.Part2Turned, name, r.RowVersion,
            x1 = f.Part1.X, y1 = f.Part1.Y, w1 = f.Part1.W, h1 = f.Part1.H, x2 = f.Part2.X, y2 = f.Part2.Y, w2 = f.Part2.W, h2 = f.Part2.H,
        }, scope.Transaction, cancellationToken: token));
        if (version is null) AppErrors.Conflict(MessageCodes.ConcurrencyConflict, new { Key = context.BranchId });
        return await ReadAsync(scope.Connection, scope.Transaction, token);

        void Range(string field, decimal value, decimal min, decimal max)
        {
            if (value < min || value > max) errors.Add(MessageCodes.LabelSizeInvalid, field, new { min, max });
            else errors.Decimal(field, value, 5, 1);
        }

        void Part(string field, LabelPart p, decimal minWidth)
        {
            Range(field + "X", p.X, 0, 120);
            Range(field + "Y", p.Y, 0, 80);
            Range(field + "W", p.W, minWidth, 120);
            Range(field + "H", p.H, 8, 80);
            if (p.X + p.W > f.WidthMm && !errors.Has(field + "W")) errors.Add(MessageCodes.LabelPartOutside, field + "W");
            if (p.Y + p.H > f.HeightMm && !errors.Has(field + "H")) errors.Add(MessageCodes.LabelPartOutside, field + "H");
        }
    }, ct);

    private sealed class Row
    {
        public string BranchName { get; set; } = "";
        public string? Preset { get; set; }
        public decimal WidthMm { get; set; }
        public decimal HeightMm { get; set; }
        public decimal GapMm { get; set; }
        public decimal Part1X { get; set; }
        public decimal Part1Y { get; set; }
        public decimal Part1W { get; set; }
        public decimal Part1H { get; set; }
        public decimal Part2X { get; set; }
        public decimal Part2Y { get; set; }
        public decimal Part2W { get; set; }
        public decimal Part2H { get; set; }
        public bool Part2Turned { get; set; }
        public string? ShopName { get; set; }
        public int RowVersion { get; set; }
    }
}
