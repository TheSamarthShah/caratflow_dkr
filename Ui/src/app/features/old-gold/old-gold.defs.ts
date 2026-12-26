import { EntityDef, FieldDef, FormLayout, GridColumnDef, GridDef } from '@cf/ui/core';

/** Lists ordered by the server: no column sorts or filters. */
const plain = (columns: GridColumnDef[]): GridColumnDef[] => columns.map((c) => ({ sortable: false, filterable: false, ...c }));
const number = (name: string, label: string, scale: number): FieldDef => ({ name, label, type: 'number', scale, align: 'end', access: 'read' });

/** Packets to be weighed. No weight, touch or value: the server doesn't send any. */
export const WAITING_GRID: GridDef = {
  entity: {
    name: 'oldGoldWaiting',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'OLD_GOLD_PACKET', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'lotNo', label: 'OLD_GOLD_PACKET', type: 'text' },
      { name: 'metal', label: 'BILL_METAL', type: 'text' },
      { name: 'takenOn', label: 'OLD_GOLD_TAKEN_ON', type: 'date' },
      { name: 'takenBy', label: 'OLD_GOLD_TAKEN_BY', type: 'text' },
      { name: 'state', label: 'OLD_GOLD_PLACE', type: 'text' },
    ],
  },
  data: 'client', paging: false, totals: false,
  columns: plain([
    { field: 'lotNo', width: 220, frozen: 'start' }, { field: 'metal', width: 100 }, { field: 'takenOn', width: 120 },
    { field: 'takenBy', width: 200 }, { field: 'state', width: 340 },
  ]),
};

export const WEIGH_FORM: EntityDef = {
  name: 'oldGoldWeigh',
  rowKey: 'lotId',
  fields: [
    { name: 'grossWt', label: 'OLD_GOLD_GROSS', type: 'number', scale: 3, min: 0, required: true, suffix: 'UNIT_GRAM' },
    { name: 'lessWt', label: 'OLD_GOLD_LESS', type: 'number', scale: 3, min: 0, suffix: 'UNIT_GRAM', hint: 'OLD_GOLD_LESS_HINT' },
    { name: 'touchPercent', label: 'BILL_TOUCH', type: 'number', scale: 3, min: 0, max: 100, required: true },
  ],
};
export const WEIGH_LAYOUT: FormLayout = { sections: [{ columns: 3, fields: ['grossWt', 'lessWt', 'touchPercent'] }] };

export const REASON_FORM: EntityDef = {
  name: 'oldGoldReason',
  rowKey: 'checkId',
  fields: [{ name: 'reason', label: 'OLD_GOLD_REASON', type: 'text', maxLength: 500, required: true }],
};
export const REASON_LAYOUT: FormLayout = { sections: [{ columns: 1, fields: ['reason'] }] };

export const BOOK_FILTER: EntityDef = {
  name: 'oldGoldFilter',
  rowKey: 'show',
  fields: [
    {
      name: 'show', label: 'OWING_SHOW', type: 'select', required: true, defaults: { add: 'OPEN' },
      options: ['OPEN', 'DIFFERENCE', 'SAFE', 'RETURNED', 'ALL'].map((code) => ({ code, label: `OLD_GOLD_SHOW_${code}` })),
    },
    { name: 'from', label: 'CASH_FROM', type: 'date' },
    { name: 'to', label: 'CASH_TO', type: 'date' },
  ],
};
export const BOOK_FILTER_LAYOUT: FormLayout = { sections: [{ columns: 4, fields: [{ name: 'show', span: 2 }, 'from', 'to'] }] };

export const BOOK_GRID: GridDef = {
  entity: {
    name: 'oldGoldLot',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'OLD_GOLD_PACKET', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'lotNo', label: 'OLD_GOLD_PACKET', type: 'text' },
      { name: 'takenOn', label: 'OLD_GOLD_TAKEN_ON', type: 'date' },
      { name: 'takenBy', label: 'OLD_GOLD_TAKEN_BY', type: 'text' },
      { name: 'placeText', label: 'OLD_GOLD_PLACE', type: 'text' },
      { name: 'metal', label: 'BILL_METAL', type: 'text' },
      number('netWt', 'BILL_NET_WT', 3),
      number('touchPercent', 'BILL_TOUCH', 3),
      number('fineWt', 'OLD_GOLD_FINE', 3),
      number('amount', 'CASH_AMOUNT', 2),
      { name: 'checkedBy', label: 'OLD_GOLD_CHECKED_BY', type: 'text' },
      number('fineDiffWt', 'OLD_GOLD_DIFF_FINE', 3),
      number('diffAmount', 'OLD_GOLD_DIFF_AMOUNT', 2),
      { name: 'marks', label: 'CASH_MARKS', type: 'text' },
    ],
  },
  data: 'client', totals: false,
  columns: plain([
    { field: 'lotNo', width: 190, frozen: 'start' }, { field: 'takenOn', width: 105 }, { field: 'takenBy', width: 140 }, { field: 'placeText', width: 130 },
    // What the owner looks for first; the bill's own figures come after it.
    { field: 'checkedBy', width: 140 }, { field: 'diffAmount', width: 120 }, { field: 'marks', width: 260 }, { field: 'amount', width: 120 },
    { field: 'metal', width: 80 }, { field: 'netWt', width: 90 }, { field: 'touchPercent', width: 85 }, { field: 'fineWt', width: 90 }, { field: 'fineDiffWt', width: 110 },
  ]),
};
