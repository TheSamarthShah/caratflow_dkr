import {
  ColumnFilter, Decimal, FieldDef, GridColumnDef, GridDef, GridQuery, isEmptyValue,
  Mode, resolveGridCellState, storageOf,
} from '@cf/ui/core';
import { lookupDisplayField } from '@cf/ui/editors';

export type GridRow = Record<string, unknown>;
export type GridTotals = Readonly<Record<string, string | number | null>>;

export function resolveColumns(def: GridDef) {
  return def.columns.map(column => {
    const field = def.entity.fields.find(f => f.name === column.field);
    if (!field) throw new Error('Unknown grid field ' + column.field);
    return { ...column, fieldDef: field, numeric: isNumeric(field) };
  });
}

function isNumeric(field: FieldDef) {
  const numericCodes = Array.isArray(field.options) && field.options.length > 0 &&
    field.options.every(option => typeof option.code === 'number');
  return !field.lookup && (storageOf(field) === 'number' || numericCodes);
}

export function gridValue(row: GridRow, field: FieldDef) {
  const name = lookupDisplayField(field);
  return (name ? row[name] : null) ?? row[field.name];
}

type Comparable = Decimal | string | null;

function normalize(value: unknown, field: FieldDef): Comparable {
  if (isEmptyValue(value)) return null;
  // ISO business dates are already ordered lexically.
  return isNumeric(field) ? Decimal.from(value) : String(value).toLowerCase();
}

function compare(a: Comparable, b: Comparable) {
  if (a === b) return 0;
  if (a === null) return -1;
  if (b === null) return 1;
  if (a instanceof Decimal && b instanceof Decimal) return a.compare(b);
  return a < b ? -1 : 1;
}

function predicate(field: FieldDef, filter: ColumnFilter) {
  const a = normalize(filter.value, field);
  const b = normalize(filter.value2, field);
  const choices = new Set(Array.isArray(filter.value) ? filter.value.map(String) : []);
  return (row: GridRow) => {
    const raw = gridValue(row, field);
    if (filter.op === 'empty') return isEmptyValue(raw);
    if (filter.op === 'in') return (Array.isArray(raw) ? raw : [raw]).some(v => choices.has(String(v)));
    const v = normalize(raw, field);
    if (v === null || a === null) return false;
    switch (filter.op) {
      case 'contains': return String(v).includes(String(a));
      case 'startsWith': return String(v).startsWith(String(a));
      case 'endsWith': return String(v).endsWith(String(a));
      case 'eq': return compare(v, a) === 0;
      case 'ne': return compare(v, a) !== 0;
      case 'gt': return compare(v, a) > 0;
      case 'lt': return compare(v, a) < 0;
      case 'between': return b !== null && compare(v, a) >= 0 && compare(v, b) <= 0;
    }
  };
}

export function filterRows<T extends GridRow>(rows: readonly T[], def: GridDef, query: Pick<GridQuery, 'filters' | 'match'>) {
  const tests = resolveColumns(def).filter(c => Object.hasOwn(query.filters, c.field))
    .map(c => predicate(c.fieldDef, query.filters[c.field]));
  if (!tests.length) return rows;
  return rows.filter(row => query.match === 'any' ? tests.some(t => t(row)) : tests.every(t => t(row)));
}

export function sortRows<T extends GridRow>(rows: readonly T[], def: GridDef, sort: GridQuery['sort']) {
  if (!sort.length) return rows;
  const columns = resolveColumns(def);
  const keys = sort.flatMap(s => {
    const col = columns.find(c => c.field === s.field);
    return col ? [{ field: col.fieldDef, sign: s.dir === 'asc' ? 1 : -1 }] : [];
  });
  // Parse each decimal once, outside the O(n log n) comparator.
  return rows.map(row => ({
    row, values: keys.map(k => normalize(gridValue(row, k.field), k.field)),
  })).sort((a, b) => {
    for (let i = 0; i < keys.length; i++) {
      const order = compare(a.values[i], b.values[i]);
      if (order) return order * keys[i].sign;
    }
    return 0;
  }).map(item => item.row);
}

export function pageRows<T>(rows: readonly T[], page: GridQuery['page']) {
  return page ? rows.slice(page.index * page.size, (page.index + 1) * page.size) : rows;
}

function summarize(rows: readonly GridRow[], column: GridColumnDef, field: FieldDef, mode: Mode) {
  let sum = Decimal.ZERO;
  let weight = Decimal.ZERO;
  let extreme: Decimal | null = null;
  let count = 0;
  const op = column.summary;
  for (const row of rows) {
    const raw = row[field.name];
    if (isEmptyValue(raw) || !resolveGridCellState(field, column, {}, mode, false, row).visible) continue;
    if (op === 'count') {
      count++;
      continue;
    }
    const value = Decimal.from(raw);
    if (!value) continue;
    if (op === 'min' || op === 'max') {
      if (!extreme || value.compare(extreme) === (op === 'min' ? -1 : 1)) extreme = value;
    } else if (op === 'weightedAvg') {
      const w = Decimal.from(row[column.summaryWeight ?? '']);
      if (!w) continue;
      sum = sum.plus(value.times(w));
      weight = weight.plus(w);
    } else {
      sum = sum.plus(value);
      count++;
    }
  }
  if (op === 'count') return count;
  const result = op === 'weightedAvg' ? sum.div(weight)
    : op === 'avg' ? sum.div(Decimal.from(count)!)
    : op === 'sum' ? sum : extreme;
  return result?.toString(field.scale ?? 2) ?? null;
}

export function gridTotals(rows: readonly GridRow[], def: GridDef, mode: Mode = 'Detail'): GridTotals {
  return Object.fromEntries(resolveColumns(def).filter(c => c.summary)
    .map(c => [c.field, summarize(rows, c, c.fieldDef, mode)]));
}

/** For in-memory screen sources, including simulated server pages. */
export function queryRows<T extends GridRow>(rows: readonly T[], def: GridDef, query: GridQuery) {
  const filtered = filterRows(rows, def, query);
  return { rows: pageRows(sortRows(filtered, def, query.sort), def.paging === false ? null : query.page),
    total: filtered.length };
}
