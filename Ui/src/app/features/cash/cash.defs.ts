import { EntityDef, FieldDef, FormLayout, GridColumnDef, GridDef } from '@cf/ui/core';

/** A grid offers sorting and filtering unless told not to; these lists are small and sorted by the server. */
const plain = (columns: GridColumnDef[]): GridColumnDef[] => columns.map((c) => ({ sortable: false, filterable: false, ...c }));

export const NOTES = [500, 200, 100, 50, 20, 10] as const;

const noteFields: FieldDef[] = NOTES.flatMap((n): FieldDef[] => [
  { name: `notes${n}`, label: `CASH_NOTES_${n}`, type: 'number', scale: 0, min: 0, max: 100_000, defaults: { add: 0 } },
  // The line amount: worked out by the engine's exact Decimal formula, never typed.
  { name: `line${n}`, label: 'CASH_LINE', type: 'number', scale: 2, access: 'read', formula: `notes${n} * ${n}` },
]);

/**
 * The count: how many notes of each kind, the coins, and the machine slips. Nothing expected: that comes only in the
 * server's answer to this count (D21).
 */
export const CASH_COUNT: EntityDef = {
  name: 'cashCount',
  rowKey: 'countKey',
  fields: [
    ...noteFields,
    // A rupee amount, not a count: coins come in too many kinds to count one by one (₹1, 2, 5, 10, 20).
    {
      name: 'coins', label: 'CASH_COINS_TOTAL', type: 'number', scale: 2, min: 0, prefix: 'UNIT_INR', hint: 'CASH_COINS_HINT',
      defaults: { add: 0 },
    },
    {
      name: 'counted', label: 'CASH_COUNTED', type: 'number', scale: 2, access: 'read', prefix: 'UNIT_INR',
      formula: 'line500 + line200 + line100 + line50 + line20 + line10 + coins',
    },
    { name: 'cardSlip', label: 'CASH_CARD_SLIP', type: 'number', scale: 2, min: 0, prefix: 'UNIT_INR', hint: 'CASH_SLIP_HINT' },
    { name: 'upiSlip', label: 'CASH_UPI_SLIP', type: 'number', scale: 2, min: 0, prefix: 'UNIT_INR', hint: 'CASH_SLIP_HINT' },
  ],
};

export const CASH_COUNT_LAYOUT: FormLayout = {
  sections: [
    { title: 'CASH_NOTES', columns: 2, fields: [...NOTES.flatMap((n) => [`notes${n}`, `line${n}`]), 'coins', 'counted'] },
    { title: 'CASH_SLIPS', columns: 2, fields: ['cardSlip', 'upiSlip'] },
  ],
};

/** Closing: the reason (needed above the shop's limit) and, for who may, money taken out now. */
export const CASH_CLOSE: EntityDef = {
  name: 'cashClose',
  rowKey: 'closeKey',
  fields: [
    { name: 'reason', label: 'CASH_REASON', type: 'text', maxLength: 500 },
    { name: 'toBank', label: 'CASH_TO_BANK', type: 'number', scale: 2, min: 0, prefix: 'UNIT_INR' },
    { name: 'byOwner', label: 'CASH_BY_OWNER', type: 'number', scale: 2, min: 0, prefix: 'UNIT_INR' },
  ],
};
export const CASH_CLOSE_LAYOUT: FormLayout = { sections: [{ columns: 3, fields: ['reason', 'toBank', 'byOwner'] }] };
export const CASH_CLOSE_REASON_ONLY: FormLayout = { sections: [{ columns: 3, fields: ['reason'] }] };

/** The kinds as the screen offers them: OTHER in two directions. */
export const ENTRY_CHOICES = ['OPENING', 'ADDED', 'EXPENSE', 'OTHER_IN', 'OTHER_OUT', 'BANK', 'OWNER'] as const;
export type EntryChoice = (typeof ENTRY_CHOICES)[number];

export function entryEntity(choices: readonly EntryChoice[]): EntityDef {
  return {
    name: 'cashEntry',
    rowKey: 'entryKey',
    fields: [
      {
        name: 'choice', label: 'CASH_KIND', type: 'select', required: true,
        options: choices.map((c) => ({ code: c, label: `CASH_CHOICE_${c}` })),
      },
      { name: 'amount', label: 'CASH_AMOUNT', type: 'number', scale: 2, min: 0, required: true, prefix: 'UNIT_INR' },
      { name: 'note', label: 'CASH_NOTE', type: 'text', maxLength: 200, hint: 'CASH_NOTE_HINT' },
    ],
  };
}
export const CASH_ENTRY_LAYOUT: FormLayout = { sections: [{ columns: 3, fields: ['choice', 'amount', 'note'] }] };

/** A correction: only why. Kind, direction and amount are the entry's own, reversed by the server. */
export const CASH_CORRECT: EntityDef = {
  name: 'cashCorrect',
  rowKey: 'correctsId',
  fields: [{ name: 'note', label: 'CASH_CORRECT_WHY', type: 'text', maxLength: 200, required: true }],
};
export const CASH_CORRECT_LAYOUT: FormLayout = { sections: [{ columns: 1, fields: ['note'] }] };

export const CASH_ENTRIES_GRID: GridDef = {
  entity: {
    name: 'cashEntryRow',
    rowKey: 'id',
    fields: [
      { name: 'time', label: 'CASH_TIME', type: 'text' },
      { name: 'direction', label: 'CASH_DIRECTION', type: 'text' },
      { name: 'kind', label: 'CASH_KIND', type: 'text' },
      { name: 'amount', label: 'CASH_AMOUNT', type: 'number', scale: 2, align: 'end' },
      { name: 'note', label: 'CASH_NOTE', type: 'text' },
      { name: 'createdBy', label: 'CASH_BY', type: 'text' },
      { name: 'marks', label: 'CASH_MARKS', type: 'text' },
    ],
  },
  data: 'client',
  totals: false,
  columns: plain([
    { field: 'time', width: 150 },
    { field: 'direction', width: 70 },
    { field: 'kind', width: 150 },
    { field: 'amount', width: 120 },
    { field: 'note', width: 260 },
    { field: 'createdBy', width: 140 },
    { field: 'marks', width: 320 },
  ]),
};

export const CASH_DAYS_FILTER: EntityDef = {
  name: 'cashDaysFilter',
  rowKey: 'from',
  fields: [
    { name: 'from', label: 'CASH_FROM', type: 'date' },
    { name: 'to', label: 'CASH_TO', type: 'date' },
  ],
};
export const CASH_DAYS_FILTER_LAYOUT: FormLayout = { sections: [{ columns: 4, fields: ['from', 'to'] }] };

export const CASH_DAYS_GRID: GridDef = {
  entity: {
    name: 'cashDay',
    rowKey: 'businessDay',
    fields: [
      { name: 'days', label: 'CASH_DAYS_COL', type: 'text' },
      { name: 'expected', label: 'CASH_EXPECTED', type: 'number', scale: 2, align: 'end' },
      { name: 'counted', label: 'CASH_COUNTED', type: 'number', scale: 2, align: 'end' },
      { name: 'difference', label: 'CASH_DIFFERENCE', type: 'number', scale: 2, align: 'end' },
      { name: 'countsText', label: 'CASH_COUNTS', type: 'text' },
      { name: 'afterFirst', label: 'CASH_AFTER_FIRST_COL', type: 'number', scale: 0, align: 'end' },
      { name: 'late', label: 'CASH_LATE', type: 'number', scale: 2, align: 'end' },
      { name: 'slips', label: 'CASH_SLIPS', type: 'text' },
      { name: 'reason', label: 'CASH_REASON', type: 'text' },
      { name: 'closed', label: 'CASH_CLOSED_COL', type: 'text' },
    ],
  },
  data: 'client',
  totals: false,
  columns: plain([
    { field: 'days', width: 170, frozen: 'start' },
    { field: 'expected', width: 120 },
    { field: 'counted', width: 120 },
    { field: 'difference', width: 110 },
    { field: 'countsText', width: 170 },
    { field: 'afterFirst', width: 110 },
    { field: 'late', width: 100 },
    { field: 'slips', width: 170 },
    { field: 'reason', width: 240 },
    { field: 'closed', width: 220 },
  ]),
};
