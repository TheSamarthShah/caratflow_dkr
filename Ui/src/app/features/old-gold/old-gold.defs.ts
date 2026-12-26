import { EntityDef, FieldDef, FormLayout, GridColumnDef, GridDef, LookupDef } from '@cf/ui/core';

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
      options: ['OPEN', 'DIFFERENCE', 'SAFE', 'SENT', 'GONE', 'RETURNED', 'ALL'].map((code) => ({ code, label: `OLD_GOLD_SHOW_${code}` })),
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

// ---- leaving the safe (step 2) ----

/** Refiner, karigar or buyer: any party, by name, code or phone. */
const RECEIVER: LookupDef = { id: 'party.any', valueField: 'id', displayField: 'name', codeField: 'partyCode', minChars: 2, textField: 'partyName' };

export const SEND_FORM: EntityDef = {
  name: 'oldGoldSend',
  rowKey: 'batchKey',
  fields: [
    { name: 'partyId', label: 'OLD_GOLD_SEND_TO', type: 'lookup', storage: 'number', lookup: RECEIVER, required: true, hint: 'OLD_GOLD_SEND_TO_HINT' },
    { name: 'partyName', label: 'OLD_GOLD_SEND_TO', type: 'text', access: 'hidden' },
    { name: 'paperNo', label: 'OLD_GOLD_PAPER_NO', type: 'text', maxLength: 60, hint: 'OLD_GOLD_PAPER_HINT' },
    { name: 'note', label: 'CASH_NOTE', type: 'text', maxLength: 200 },
  ],
};
export const SEND_LAYOUT: FormLayout = { sections: [{ columns: 4, fields: [{ name: 'partyId', span: 2 }, 'paperNo', 'note'] }] };

/** What is in the safe, to be ticked (Space). */
export const SAFE_GRID: GridDef = {
  entity: {
    name: 'oldGoldSafe',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'OLD_GOLD_PACKET', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'lotNo', label: 'OLD_GOLD_PACKET', type: 'text' },
      { name: 'metal', label: 'BILL_METAL', type: 'text' },
      { name: 'takenOn', label: 'OLD_GOLD_TAKEN_ON', type: 'date' },
      { name: 'what', label: 'BILL_GOLD_DESCRIPTION', type: 'text' },
      number('grossWt', 'OLD_GOLD_GROSS', 3),
      number('fineWt', 'OLD_GOLD_FINE', 3),
      number('amount', 'CASH_AMOUNT', 2),
      { name: 'marks', label: 'CASH_MARKS', type: 'text' },
    ],
  },
  data: 'client', paging: false, totals: false, selection: 'multiple',
  columns: plain([
    { field: 'lotNo', width: 200 }, { field: 'metal', width: 90 }, { field: 'takenOn', width: 110 }, { field: 'what', width: 200 },
    { field: 'grossWt', width: 120 }, { field: 'fineWt', width: 110 }, { field: 'amount', width: 130 }, { field: 'marks', width: 230 },
  ]),
};

export const BATCH_FILTER: EntityDef = {
  name: 'oldGoldBatchFilter',
  rowKey: 'show',
  fields: [
    {
      name: 'show', label: 'OWING_SHOW', type: 'select', required: true, defaults: { add: 'OUT' },
      options: ['OUT', 'ALL'].map((code) => ({ code, label: `OLD_GOLD_BATCHES_${code}` })),
    },
    { name: 'from', label: 'CASH_FROM', type: 'date' },
    { name: 'to', label: 'CASH_TO', type: 'date' },
  ],
};

export const BATCH_GRID: GridDef = {
  entity: {
    name: 'oldGoldBatch',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'OLD_GOLD_BATCH', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'batchNo', label: 'OLD_GOLD_BATCH', type: 'text' },
      { name: 'sentOn', label: 'OLD_GOLD_SENT_ON', type: 'date' },
      { name: 'partyName', label: 'OLD_GOLD_SEND_TO', type: 'text' },
      { name: 'state', label: 'OLD_GOLD_OUTCOME', type: 'text' },
      number('packets', 'OLD_GOLD_PACKETS', 0),
      number('fineWt', 'OLD_GOLD_EXPECTED', 3),
      number('fineBackWt', 'OLD_GOLD_CAME_BACK', 3),
      number('lossWt', 'OLD_GOLD_LOSS', 3),
      number('lossPercent', 'OLD_GOLD_LOSS_PERCENT', 2),
      number('amount', 'OLD_GOLD_GIVEN', 2),
      { name: 'sentBy', label: 'OLD_GOLD_SENT_BY', type: 'text' },
    ],
  },
  data: 'client', totals: false,
  columns: plain([
    { field: 'batchNo', width: 150, frozen: 'start' }, { field: 'sentOn', width: 105 }, { field: 'partyName', width: 190 }, { field: 'state', width: 190 },
    { field: 'packets', width: 80 }, { field: 'fineWt', width: 115 }, { field: 'fineBackWt', width: 115 }, { field: 'lossWt', width: 95 },
    { field: 'lossPercent', width: 85 }, { field: 'amount', width: 130 }, { field: 'sentBy', width: 140 },
  ]),
};

/** What became of a batch. The rules live on the fields: only what belongs to the outcome can be typed. */
const only = (outcome: string) => ({ access: 'hidden' as const, rules: [{ when: { field: 'outcome', in: [outcome] }, then: { access: 'edit' as const, required: true } }] });
export const RESULT_FORM: EntityDef = {
  name: 'oldGoldResult',
  rowKey: 'resultKey',
  fields: [
    {
      name: 'outcome', label: 'OLD_GOLD_OUTCOME', type: 'select', required: true, defaults: { add: 'MELTED' },
      options: ['MELTED', 'SOLD', 'BACK'].map((code) => ({ code, label: `OLD_GOLD_OUTCOME_${code}` })),
    },
    { name: 'barWt', label: 'OLD_GOLD_BAR_WT', type: 'number', scale: 3, min: 0, suffix: 'UNIT_GRAM', ...only('MELTED') },
    { name: 'touchPercent', label: 'OLD_GOLD_BAR_TOUCH', type: 'number', scale: 3, min: 0, max: 100, ...only('MELTED') },
    { name: 'saleAmount', label: 'OLD_GOLD_SALE_AMOUNT', type: 'number', scale: 2, min: 0, prefix: 'UNIT_INR', hint: 'OLD_GOLD_SALE_HINT', ...only('SOLD') },
    { name: 'charges', label: 'OLD_GOLD_CHARGES', type: 'number', scale: 2, min: 0, prefix: 'UNIT_INR', hint: 'OLD_GOLD_CHARGES_HINT' },
    { name: 'paperNo', label: 'OLD_GOLD_RESULT_PAPER', type: 'text', maxLength: 60 },
    { name: 'note', label: 'CASH_NOTE', type: 'text', maxLength: 500 },
  ],
};
export const RESULT_LAYOUT: FormLayout = {
  sections: [{ columns: 4, fields: ['outcome', 'barWt', 'touchPercent', 'saleAmount', 'charges', 'paperNo', { name: 'note', span: 2 }] }],
};
