import { EntityDef, FieldDef, FormLayout, GridColumnDef, GridDef, LookupDef } from '@cf/ui/core';
import { PURITY_LOOKUP, SUPPLIER_LOOKUP } from '../stock/tag-entry/tag-entry.entity';

/** Lists ordered by the server: no column sorts or filters. */
const plain = (columns: GridColumnDef[]): GridColumnDef[] => columns.map((c) => ({ sortable: false, filterable: false, ...c }));
const number = (name: string, label: string, scale: number): FieldDef => ({ name, label, type: 'number', scale, align: 'end', access: 'read' });
const text = (name: string, label: string): FieldDef => ({ name, label, type: 'text' });

// ---- a new bill: header, lines, totals ----

export const PURCHASE_HEADER: EntityDef = {
  name: 'purchaseHeader',
  rowKey: 'supplierBillNo',
  fields: [
    { name: 'supplierId', label: 'TAG_SUPPLIER', type: 'lookup', storage: 'number', required: true, lookup: SUPPLIER_LOOKUP, hint: 'PURCHASE_SUPPLIER_HINT' },
    { name: 'supplierName', label: 'TAG_SUPPLIER', type: 'text', access: 'hidden' },
    { name: 'supplierBillNo', label: 'PURCHASE_THEIR_NO', type: 'text', required: true, maxLength: 40 },
    { name: 'supplierBillDate', label: 'PURCHASE_THEIR_DATE', type: 'date', required: true },
    { name: 'payBy', label: 'PURCHASE_PAY_BY', type: 'date' },
    { name: 'note', label: 'CASH_NOTE', type: 'text', maxLength: 200 },
  ],
};
export const PURCHASE_HEADER_LAYOUT: FormLayout = {
  sections: [{ columns: 6, fields: [{ name: 'supplierId', span: 2 }, 'supplierBillNo', 'supplierBillDate', 'payBy', 'note'] }],
};

/** Category without its default making: that belongs to a tag. */
const LINE_CATEGORY: LookupDef = {
  id: 'inventory.category', valueField: 'id', displayField: 'name', codeField: 'code', textField: 'categoryName', map: { metalType: 'metalType' },
};

/**
 * Lines as on the paper. The weight charged and, with a rate, the amount are written by the screen (purchase-math.ts); the server
 * works them out again and refuses other values. Without a rate the amount is typed.
 */
export const PURCHASE_LINES: GridDef = {
  entity: {
    name: 'purchaseLine',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'PURCHASE_LINE', type: 'number', key: 'auto' },
      { name: 'categoryId', label: 'TAG_CATEGORY', type: 'lookup', storage: 'number', required: true, lookup: LINE_CATEGORY },
      { name: 'categoryName', label: 'TAG_CATEGORY', type: 'text', access: 'hidden' },
      { name: 'metalType', label: 'TAG_METAL', type: 'text', access: 'hidden' },
      { name: 'purityId', label: 'TAG_PURITY', type: 'lookup', storage: 'number', required: true, lookup: PURITY_LOOKUP },
      { name: 'purityCode', label: 'TAG_PURITY', type: 'text', access: 'hidden' },
      { name: 'touchPercent', label: 'TAG_TOUCH', type: 'number', access: 'hidden', scale: 3 },
      { name: 'pieces', label: 'PURCHASE_PIECES', type: 'number', required: true, min: 1, scale: 0 },
      { name: 'grossWt', label: 'TAG_GROSS_WT', type: 'number', required: true, min: 0, precision: 12, scale: 3 },
      { name: 'stoneWt', label: 'TAG_STONE_WT', type: 'number', min: 0, precision: 12, scale: 3, defaults: { add: 0 } },
      { name: 'netWt', label: 'TAG_NET_WT', type: 'number', access: 'read', scale: 3, formula: 'grossWt - stoneWt' },
      { name: 'chargedPercent', label: 'PURCHASE_CHARGED', type: 'number', min: 0, max: 150, precision: 6, scale: 3 },
      { name: 'chargedFineWt', label: 'PURCHASE_CHARGED_FINE', type: 'number', access: 'read', scale: 3 },
      { name: 'ratePerGram', label: 'PURCHASE_RATE', type: 'number', min: 0, precision: 12, scale: 4 },
      { name: 'extraAmount', label: 'PURCHASE_EXTRA', type: 'number', min: 0, precision: 14, scale: 2, defaults: { add: 0 } },
      { name: 'amount', label: 'CASH_AMOUNT', type: 'number', required: true, min: 0, precision: 14, scale: 2 },
    ],
  },
  editable: true, paging: false, showRowNumbers: true, totals: true,
  columns: [
    { field: 'categoryId', editable: true, width: 150 }, { field: 'purityId', editable: true, width: 90 },
    { field: 'pieces', editable: true, width: 80, summary: 'sum' }, { field: 'grossWt', editable: true, width: 110, summary: 'sum' },
    { field: 'stoneWt', editable: true, width: 110, summary: 'sum' }, { field: 'netWt', width: 110, summary: 'sum' },
    { field: 'chargedPercent', editable: true, width: 110 }, { field: 'chargedFineWt', width: 120, summary: 'sum' },
    { field: 'ratePerGram', editable: true, width: 120 }, { field: 'extraAmount', editable: true, width: 130, summary: 'sum' },
    { field: 'amount', editable: true, width: 140, summary: 'sum' },
  ],
};

const rupees = (name: string, label: string, more: Partial<FieldDef> = {}): FieldDef =>
  ({ name, label, type: 'number', precision: 14, scale: 2, prefix: 'UNIT_INR', align: 'end', ...more });

export const PURCHASE_TOTALS: EntityDef = {
  name: 'purchaseTotals',
  rowKey: 'totalAmount',
  fields: [
    // The lines' sum: written by the screen.
    rupees('goodsAmount', 'PURCHASE_GOODS', { access: 'read', defaults: { add: 0 } }),
    rupees('otherAmount', 'PURCHASE_OTHER', { min: 0, defaults: { add: 0 }, hint: 'PURCHASE_OTHER_HINT' }),
    rupees('gstAmount', 'PURCHASE_GST', { min: 0, defaults: { add: 0 }, hint: 'PURCHASE_GST_HINT' }),
    rupees('roundOff', 'PURCHASE_ROUND', { min: -10, max: 10, defaults: { add: 0 } }),
    rupees('expected', 'PURCHASE_EXPECTED', { access: 'read', formula: 'goodsAmount + otherAmount + gstAmount + roundOff' }),
    rupees('totalAmount', 'PURCHASE_TOTAL', { required: true, min: 0, hint: 'PURCHASE_TOTAL_HINT' }),
  ],
};
export const PURCHASE_TOTALS_LAYOUT: FormLayout = {
  sections: [{ columns: 6, fields: ['goodsAmount', 'otherAmount', 'gstAmount', 'roundOff', 'expected', 'totalAmount'] }],
};

// ---- the list ----

export const PURCHASE_FILTER: EntityDef = {
  name: 'purchaseFilter',
  rowKey: 'show',
  fields: [
    {
      name: 'show', label: 'OWING_SHOW', type: 'select', required: true, defaults: { add: 'OPEN' },
      options: ['OPEN', 'ALL'].map((code) => ({ code, label: `PURCHASES_${code}` })),
    },
    { name: 'from', label: 'CASH_FROM', type: 'date' },
    { name: 'to', label: 'CASH_TO', type: 'date' },
  ],
};
export const PURCHASE_FILTER_LAYOUT: FormLayout = { sections: [{ columns: 4, fields: [{ name: 'show', span: 2 }, 'from', 'to'] }] };

export const PURCHASES_GRID: GridDef = {
  entity: {
    name: 'purchaseBill',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'PURCHASE_NO', type: 'number', key: 'auto', access: 'hidden' },
      text('billNo', 'PURCHASE_NO'),
      { name: 'enteredOn', label: 'PURCHASE_ENTERED', type: 'date' },
      text('supplierName', 'TAG_SUPPLIER'),
      text('supplierBillNo', 'PURCHASE_THEIR_NO'),
      number('pieces', 'PURCHASE_PIECES', 0),
      number('left', 'PURCHASE_LEFT', 0),
      number('totalAmount', 'PURCHASE_TOTAL', 2),
      { name: 'payBy', label: 'PURCHASE_PAY_BY', type: 'date' },
      text('marks', 'CASH_MARKS'),
    ],
  },
  data: 'client', totals: false,
  columns: plain([
    { field: 'billNo', width: 175, frozen: 'start' }, { field: 'enteredOn', width: 110 }, { field: 'supplierName', width: 220 }, { field: 'supplierBillNo', width: 150 },
    { field: 'pieces', width: 80 }, { field: 'left', width: 110 }, { field: 'totalAmount', width: 150 }, { field: 'payBy', width: 110 }, { field: 'marks', width: 210 },
  ]),
};

// ---- one bill ----

/** The line that Alt+T and Alt+C work on is the ticked one. */
export const BILL_LINES: GridDef = {
  entity: {
    name: 'purchaseStoredLine',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'PURCHASE_LINE', type: 'number', key: 'auto', access: 'hidden' },
      text('what', 'PURCHASE_LINE'),
      number('pieces', 'PURCHASE_PIECES', 0),
      number('taggedPieces', 'PURCHASE_TAGGED', 0),
      number('left', 'PURCHASE_LEFT', 0),
      number('netWt', 'TAG_NET_WT', 3),
      number('leftWt', 'PURCHASE_LEFT_WT', 3),
      number('chargedPercent', 'PURCHASE_CHARGED', 3),
      number('chargedFineWt', 'PURCHASE_CHARGED_FINE', 3),
      number('ratePerGram', 'PURCHASE_RATE', 4),
      number('extraAmount', 'PURCHASE_EXTRA', 2),
      number('amount', 'CASH_AMOUNT', 2),
    ],
  },
  data: 'client', paging: false, totals: false, selection: 'single',
  columns: plain([
    { field: 'what', width: 190 }, { field: 'pieces', width: 75 }, { field: 'taggedPieces', width: 85 }, { field: 'left', width: 100 }, { field: 'netWt', width: 100 },
    { field: 'leftWt', width: 115 }, { field: 'chargedPercent', width: 100 }, { field: 'chargedFineWt', width: 115 }, { field: 'ratePerGram', width: 110 },
    { field: 'extraAmount', width: 120 }, { field: 'amount', width: 125 },
  ]),
};

export const PURCHASE_REASON: EntityDef = {
  name: 'purchaseReason',
  rowKey: 'reason',
  fields: [{ name: 'reason', label: 'PURCHASE_REASON', type: 'text', required: true, maxLength: 200 }],
};
export const PURCHASE_REASON_LAYOUT: FormLayout = { sections: [{ columns: 1, fields: ['reason'] }] };

// ---- the supplier's account ----

export const ACCOUNT_SUPPLIER: EntityDef = {
  name: 'supplierAccount',
  rowKey: 'supplierId',
  fields: [
    { name: 'supplierId', label: 'TAG_SUPPLIER', type: 'lookup', storage: 'number', lookup: SUPPLIER_LOOKUP },
    { name: 'supplierName', label: 'TAG_SUPPLIER', type: 'text', access: 'hidden' },
  ],
};
export const ACCOUNT_SUPPLIER_LAYOUT: FormLayout = { sections: [{ columns: 3, fields: ['supplierId'] }] };

export const SUPPLIER_LINES: GridDef = {
  entity: {
    name: 'supplierAccountLine',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'PURCHASE_NO', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'day', label: 'BILLS_DATE', type: 'date' },
      text('doc', 'ACCOUNT_DOC'),
      text('supplierBillNo', 'PURCHASE_THEIR_NO'),
      text('branchName', 'ACCOUNT_BRANCH'),
      { name: 'payBy', label: 'PURCHASE_PAY_BY', type: 'date' },
      number('amount', 'CASH_AMOUNT', 2),
      number('balance', 'PURCHASE_WE_OWE', 2),
    ],
  },
  data: 'client', totals: false,
  columns: plain([
    { field: 'day', width: 110 }, { field: 'doc', width: 270 }, { field: 'supplierBillNo', width: 160 }, { field: 'branchName', width: 160 }, { field: 'payBy', width: 110 },
    { field: 'amount', width: 160 }, { field: 'balance', width: 170 },
  ]),
};
