using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>
/// D5 guard for every future migration: a column named like a weight must be NUMERIC(12,3) grams and a
/// column named like money NUMERIC(14,2). Reads the migrated schema, so a new table that gets it wrong
/// fails here before it ships.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class NumericScaleTests(PostgresFixture db)
{
    /// <summary>Named like a weight but not one: a unit conversion factor, a stone weight's unit code (CT / G).</summary>
    private static readonly HashSet<string> NotWeights = ["core.units.conversion_to_grams", "inventory.tag_stone.weight_unit"];

    [Fact]
    public async Task Weight_and_money_columns_use_the_D5_scales()
    {
        await using var conn = db.OpenClient(db.ClientA);
        var columns = await conn.QueryAsync<Column>("""
            SELECT table_schema || '.' || table_name || '.' || column_name AS name,
                   column_name AS short_name, data_type, numeric_precision, numeric_scale
            FROM information_schema.columns
            WHERE table_schema IN ('core', 'inventory', 'purchase', 'sales', 'labour', 'orders', 'ledger')
            """);

        var wrong = new List<string>();
        foreach (var c in columns)
        {
            var n = c.ShortName;
            var isWeight = (n.EndsWith("_grams") || n.EndsWith("_wt") || n.Contains("weight")) && !NotWeights.Contains(c.Name);
            var isMoney = n.EndsWith("_inr") || n.Contains("amount");

            if (isWeight && !c.Is(12, 3)) wrong.Add($"{c.Name} is {c.Describe()}, weights are NUMERIC(12,3)");
            if (isMoney && !c.Is(14, 2)) wrong.Add($"{c.Name} is {c.Describe()}, money is NUMERIC(14,2)");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public async Task Metal_limit_is_grams_with_3_decimals()
    {
        await using var conn = db.OpenClient(db.ClientA);
        var c = await conn.QuerySingleAsync<Column>("""
            SELECT column_name AS name, column_name AS short_name, data_type, numeric_precision, numeric_scale
            FROM information_schema.columns
            WHERE table_schema = 'core' AND table_name = 'parties' AND column_name = 'metal_limit_grams'
            """);
        Assert.True(c.Is(12, 3), c.Describe());
    }

    private sealed record Column(string Name, string ShortName, string DataType, int? NumericPrecision, int? NumericScale)
    {
        public bool Is(int precision, int scale) => DataType == "numeric" && NumericPrecision == precision && NumericScale == scale;
        public string Describe() => DataType == "numeric" ? $"NUMERIC({NumericPrecision},{NumericScale})" : DataType;
    }
}
