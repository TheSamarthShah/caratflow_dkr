import { describe, expect, it } from 'vitest';
import entity from './change-history.entity.json';

/**
 * Every table with change history (ChangeHistoryTables in the API, D15) has a name in the report's rows: without one the
 * report shows `sales.invoice_line`. Keep this list in step with ChangeHistoryTables.All.
 */
const TABLES = [
  'core.branches', 'core.users', 'core.parties', 'core.metal_purities', 'core.units', 'core.tax_rules', 'core.system_settings',
  'inventory.item_category', 'inventory.stone_type', 'inventory.tag', 'inventory.tag_stone', 'inventory.tag_huid',
  'sales.invoice', 'sales.invoice_line', 'sales.invoice_old_gold', 'sales.invoice_payment', 'sales.invoice_refund',
  'inventory.stock_count',
];

describe('change history rows', () => {
  it('name every table that has change history', () => {
    const table = entity.fields.find((f) => f.name === 'tableName') as { options: { code: string }[] };
    expect(TABLES.filter((t) => !table.options.some((o) => o.code === t))).toEqual([]);
  });
});
