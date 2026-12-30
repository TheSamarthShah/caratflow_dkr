import { EntityDef, FormLayout, GridDef, Rule } from '@cf/ui/core';
import { SUPPLIER_LOOKUP } from '../stock/tag-entry/tag-entry.entity';
import { MODES, number, plain, rupees, text } from './purchase.defs';

// ---- a new return ----

export const RETURN_FORM: EntityDef = {
  name: 'supplierReturn',
  rowKey: 'supplierId',
  fields: [
    // The rows belong to one supplier: with a row in the list, the supplier stays.
    {
      name: 'supplierId', label: 'TAG_SUPPLIER', type: 'lookup', storage: 'number', required: true, lookup: SUPPLIER_LOOKUP, hint: 'RETURN_SUPPLIER_HINT',
      rules: [{ when: { field: 'hasRows', in: [true] }, then: { access: 'read' } }],
    },
    { name: 'supplierName', label: 'TAG_SUPPLIER', type: 'text', access: 'hidden' },
    { name: 'hasRows', label: 'RETURN_ROWS', type: 'checkbox', access: 'hidden', defaults: { add: false } },
    { name: 'note', label: 'CASH_NOTE', type: 'text', maxLength: 200 },
  ],
};
export const RETURN_FORM_LAYOUT: FormLayout = { sections: [{ columns: 6, fields: [{ name: 'supplierId', span: 2 }, { name: 'note', span: 3 }] }] };

/** Only for pieces without a tag: a tagged one is always one piece, and its stones are on the tag. */
const LOOSE: Rule[] = [{ when: { field: 'loose', in: [true] }, then: { access: 'edit' } }];

/**
 * What goes back. The scales come first: the tag's or the bill's weight, and the difference, appear only after a weight is typed. Shares
 * and amounts come from the server; an amount changed by hand stays (return-entry.ts).
 */
export const RETURN_ROWS: GridDef = {
  entity: {
    name: 'supplierReturnRow',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'RETURN_ROWS', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'loose', label: 'RETURN_ROWS', type: 'checkbox', access: 'hidden' },
      { name: 'tagId', label: 'TAG_NO', type: 'number', access: 'hidden' },
      { name: 'rowVersion', label: 'TAG_NO', type: 'number', access: 'hidden' },
      { name: 'billLineId', label: 'PURCHASE_LINE', type: 'number', access: 'hidden' },
      { ...text('what', 'RETURN_WHAT'), access: 'read' },
      { ...text('bill', 'PURCHASE_THEIR_NO'), access: 'read' },
      { name: 'missing', label: 'RETURN_NEVER_CAME', type: 'checkbox', access: 'read', rules: LOOSE },
      { name: 'pieces', label: 'PURCHASE_PIECES', type: 'number', scale: 0, min: 1, align: 'end', access: 'read', rules: LOOSE },
      { name: 'grossWt', label: 'RETURN_WEIGHED', type: 'number', precision: 12, scale: 3, min: 0, align: 'end' },
      { name: 'stoneWt', label: 'TAG_STONE_WT', type: 'number', precision: 12, scale: 3, min: 0, align: 'end', access: 'read', rules: LOOSE },
      number('expected', 'RETURN_TAG_WEIGHT', 3),
      number('difference', 'RETURN_DIFFERENCE', 3),
      number('shareGoods', 'RETURN_SHARE_GOODS', 2),
      number('shareGst', 'RETURN_SHARE_GST', 2),
      { name: 'goodsAmount', label: 'RETURN_GOODS', type: 'number', precision: 14, scale: 2, min: 0, align: 'end' },
      { name: 'gstAmount', label: 'PURCHASE_GST', type: 'number', precision: 14, scale: 2, min: 0, align: 'end' },
      { name: 'reason', label: 'PURCHASE_REASON', type: 'text', maxLength: 200 },
    ],
  },
  editable: true, allowAdd: false, paging: false, showRowNumbers: true, totals: false,
  columns: plain([
    { field: 'what', width: 230 }, { field: 'bill', width: 110 }, { field: 'missing', width: 80, editable: true }, { field: 'pieces', width: 70, editable: true },
    { field: 'grossWt', width: 100, editable: true }, { field: 'stoneWt', width: 90, editable: true }, { field: 'expected', width: 95 }, { field: 'difference', width: 90 },
    { field: 'shareGoods', width: 115 }, { field: 'goodsAmount', width: 120, editable: true }, { field: 'shareGst', width: 100 }, { field: 'gstAmount', width: 105, editable: true },
    { field: 'reason', width: 200, editable: true },
  ]),
};

/** Bill lines of this supplier with pieces that never got a tag. Enter puts one into the list. */
export const RETURNABLE_LINES: GridDef = {
  entity: {
    name: 'returnableLine',
    rowKey: 'billLineId',
    fields: [
      { name: 'billLineId', label: 'PURCHASE_LINE', type: 'number', key: 'auto', access: 'hidden' },
      text('what', 'PURCHASE_LINE'),
      text('supplierBillNo', 'PURCHASE_THEIR_NO'),
      { name: 'supplierBillDate', label: 'PURCHASE_THEIR_DATE', type: 'date' },
      text('billNo', 'PURCHASE_NO'),
      number('piecesLeft', 'RETURN_NO_TAG', 0),
      text('marks', 'CASH_MARKS'),
    ],
  },
  data: 'client', paging: false, totals: false,
  columns: plain([
    { field: 'what', width: 220 }, { field: 'supplierBillNo', width: 150 }, { field: 'supplierBillDate', width: 120 }, { field: 'billNo', width: 190 },
    { field: 'piecesLeft', width: 130 }, { field: 'marks', width: 200 },
  ]),
};

// ---- the supplier's credit note ----

const noteForm = (confirmation: boolean): EntityDef => ({
  name: confirmation ? 'supplierConfirmation' : 'supplierCreditNote',
  rowKey: 'noteNo',
  fields: [
    { name: 'noteNo', label: confirmation ? 'CREDIT_NOTE_CONFIRM_NO' : 'CREDIT_NOTE_NO', type: 'text', maxLength: 40, required: !confirmation },
    { name: 'noteDate', label: 'CREDIT_NOTE_DATE', type: 'date', required: !confirmation },
    rupees('taxableAmount', confirmation ? 'CASH_AMOUNT' : 'CREDIT_NOTE_TAXABLE', { required: true, min: 0 }),
    ...(confirmation ? [] : [rupees('gstAmount', 'PURCHASE_GST', { required: true, min: 0 })]),
  ],
});
/** Without a GSTIN there is no GST credit note: his written word instead, a number or a date, and no GST. */
export const CREDIT_NOTE = { NOTE: noteForm(false), CONFIRMATION: noteForm(true) } as const;
export const CREDIT_NOTE_LAYOUT = {
  NOTE: { sections: [{ columns: 4, fields: ['noteNo', 'noteDate', 'taxableAmount', 'gstAmount'] }] },
  CONFIRMATION: { sections: [{ columns: 3, fields: ['noteNo', 'noteDate', 'taxableAmount'] }] },
} satisfies Record<string, FormLayout>;

// ---- returns, and the ones that wait for a credit note ----

const ALL_ONLY: Rule[] = [{ when: { field: 'show', in: ['WAITING'] }, then: { access: 'hidden' } }];
export const RETURNS_FILTER: EntityDef = {
  name: 'supplierReturnsFilter',
  rowKey: 'show',
  fields: [
    {
      name: 'show', label: 'OWING_SHOW', type: 'select', required: true, defaults: { add: 'WAITING' },
      options: ['WAITING', 'ALL'].map((code) => ({ code, label: `RETURNS_${code}` })),
    },
    { name: 'from', label: 'CASH_FROM', type: 'date', rules: ALL_ONLY },
    { name: 'to', label: 'CASH_TO', type: 'date', rules: ALL_ONLY },
    { name: 'supplierId', label: 'TAG_SUPPLIER', type: 'lookup', storage: 'number', lookup: SUPPLIER_LOOKUP },
    { name: 'supplierName', label: 'TAG_SUPPLIER', type: 'text', access: 'hidden' },
  ],
};
export const RETURNS_FILTER_LAYOUT: FormLayout = { sections: [{ columns: 6, fields: [{ name: 'show', span: 2 }, 'from', 'to', { name: 'supplierId', span: 2 }] }] };

export const RETURNS_GRID: GridDef = {
  entity: {
    name: 'supplierReturnListRow',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'RETURN_NO', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'day', label: 'BILLS_DATE', type: 'date' },
      text('returnNo', 'RETURN_NO'),
      text('supplierName', 'TAG_SUPPLIER'),
      number('days', 'RETURNS_DAYS', 0),
      number('pieces', 'PURCHASE_PIECES', 0),
      number('missingPieces', 'RETURN_NEVER_CAME', 0),
      number('goodsAmount', 'RETURN_GOODS', 2),
      number('gstAmount', 'PURCHASE_GST', 2),
      number('totalAmount', 'PURCHASE_TOTAL', 2),
      text('creditNote', 'CREDIT_NOTE_TITLE'),
      text('createdBy', 'CASH_BY'),
      text('marks', 'CASH_MARKS'),
    ],
  },
  data: 'client', totals: false,
  columns: plain([
    { field: 'day', width: 100 }, { field: 'returnNo', width: 180 }, { field: 'supplierName', width: 200 }, { field: 'days', width: 80 }, { field: 'totalAmount', width: 130 },
    { field: 'goodsAmount', width: 130 }, { field: 'gstAmount', width: 110 }, { field: 'pieces', width: 80 }, { field: 'missingPieces', width: 100 },
    { field: 'creditNote', width: 260 }, { field: 'createdBy', width: 110 }, { field: 'marks', width: 230 },
  ]),
};

// ---- money back from a supplier ----

export const MONEY_BACK_FORM: EntityDef = {
  name: 'supplierMoneyBack',
  rowKey: 'supplierId',
  fields: [
    { name: 'supplierId', label: 'TAG_SUPPLIER', type: 'lookup', storage: 'number', required: true, lookup: SUPPLIER_LOOKUP },
    { name: 'supplierName', label: 'TAG_SUPPLIER', type: 'text', access: 'hidden' },
    rupees('amount', 'CASH_AMOUNT', { required: true, min: 0 }),
    { name: 'mode', label: 'BILL_PAY_MODE', type: 'select', required: true, defaults: { add: 'BANK' }, options: MODES },
    {
      name: 'reference', label: 'BILL_PAY_REFERENCE', type: 'text', maxLength: 60,
      rules: [{ when: { field: 'mode', in: ['UPI', 'BANK', 'CHEQUE'] }, then: { required: true } }],
    },
    {
      name: 'chequeDate', label: 'SUPPLIER_CHEQUE_DAY', type: 'date', access: 'hidden',
      rules: [{ when: { field: 'mode', in: ['CHEQUE'] }, then: { access: 'edit', required: true } }],
    },
    { name: 'note', label: 'CASH_NOTE', type: 'text', maxLength: 200 },
  ],
};
export const MONEY_BACK_LAYOUT: FormLayout = { sections: [{ columns: 6, fields: [{ name: 'supplierId', span: 2 }, 'amount', 'mode', 'reference', 'chequeDate', { name: 'note', span: 2 }] }] };

/** Under the payments, in the same days. */
export const MONEY_BACK_GRID: GridDef = {
  entity: {
    name: 'supplierMoneyBackRow',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'MONEY_BACK_NO', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'day', label: 'BILLS_DATE', type: 'date' },
      text('moneyBackNo', 'MONEY_BACK_NO'),
      text('supplierName', 'TAG_SUPPLIER'),
      text('modeText', 'BILL_PAY_MODE'),
      text('reference', 'BILL_PAY_REFERENCE'),
      number('amount', 'CASH_AMOUNT', 2),
      text('createdBy', 'CASH_BY'),
      text('marks', 'CASH_MARKS'),
    ],
  },
  data: 'client', paging: false, totals: false,
  columns: plain([
    { field: 'day', width: 100 }, { field: 'moneyBackNo', width: 180 }, { field: 'supplierName', width: 200 }, { field: 'modeText', width: 120 }, { field: 'reference', width: 160 },
    { field: 'amount', width: 130 }, { field: 'createdBy', width: 120 }, { field: 'marks', width: 260 },
  ]),
};
