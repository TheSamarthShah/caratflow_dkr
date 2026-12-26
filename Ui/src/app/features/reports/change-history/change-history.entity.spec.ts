import { describe, expect, it } from 'vitest';
import filter from './change-history-filter.entity.json';
import entity from './change-history.entity.json';

/**
 * Every table with change history (ChangeHistoryTables in the API, D15) has a name in the report's rows: without one the
 * report shows `sales.invoice_line`. Keep this list in step with ChangeHistoryTables.All.
 */
const TABLES = [
  'core.branches', 'core.users', 'core.parties', 'core.metal_purities', 'core.units', 'core.tax_rules', 'core.system_settings',
  'inventory.item_category', 'inventory.stone_type', 'inventory.tag', 'inventory.tag_stone', 'inventory.tag_huid',
  'sales.invoice', 'sales.invoice_line', 'sales.invoice_old_gold', 'sales.invoice_payment', 'sales.invoice_refund',
  'inventory.stock_count', 'cash.movement', 'cash.count', 'cash.closing', 'summary.setting', 'inventory.tag_label_setting',
  'ledger.account_entry', 'ledger.receipt', 'ledger.receipt_bill',
];

interface Option { code: string; label: string }
const options = (def: { fields: object[] }) =>
  ((def.fields as { name: string; options?: Option[] }[]).find((f) => f.name === 'tableName')!.options ?? [])
    .map(({ code, label }) => ({ code, label })).sort((a, b) => a.code.localeCompare(b.code));

describe('change history rows', () => {
  it('name every table that has change history', () => {
    expect(options(entity).map((o) => o.code)).toEqual([...TABLES].sort((a, b) => a.localeCompare(b)));
  });

  it('and the filter list the same tables with the same names', () => {
    expect(options(filter)).toEqual(options(entity));
  });
});
