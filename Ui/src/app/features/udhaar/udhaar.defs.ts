import { EntityDef, FieldDef, FormLayout, GridColumnDef, GridDef, LookupDef } from '@cf/ui/core';

/** Lists ordered by the server (oldest first, running balance): no column sorts or filters. */
const plain = (columns: GridColumnDef[]): GridColumnDef[] => columns.map((c) => ({ sortable: false, filterable: false, ...c }));
const money = (name: string, label: string): FieldDef => ({ name, label, type: 'number', scale: 2, align: 'end', access: 'read' });

/** The bill's customer lookup (exact code or phone + Enter picks directly), without the bill's snapshot fields. */
export const ACCOUNT_LOOKUP: LookupDef = {
  id: 'party.customer', valueField: 'id', displayField: 'name', codeField: 'partyCode', minChars: 2,
  textField: 'partyName', map: { phone: 'phone' },
};

const CUSTOMER_FIELDS: FieldDef[] = [
  { name: 'partyId', label: 'BILL_PARTY', type: 'lookup', storage: 'number', lookup: ACCOUNT_LOOKUP, required: true, hint: 'ACCOUNT_PARTY_HINT' },
  { name: 'partyName', label: 'BILL_PARTY', type: 'text', access: 'hidden' },
  { name: 'phone', label: 'BILL_CUST_PHONE', type: 'text', access: 'read' },
];

/** A receipt, and paying credit back (whose reason must be given: it takes money out of the drawer). */
export const receiptForm = (payBack: boolean): EntityDef => ({
  name: 'udhaarReceipt',
  rowKey: 'receiptKey',
  fields: [
    ...CUSTOMER_FIELDS,
    { name: 'amount', label: 'RECEIPT_AMOUNT', type: 'number', scale: 2, min: 0, required: true, prefix: 'UNIT_INR' },
    {
      name: 'mode', label: 'BILL_PAY_MODE', type: 'select', required: true, defaults: { add: 'CASH' },
      options: ['CASH', 'CARD', 'UPI', 'BANK', 'CHEQUE'].map((code) => ({ code, label: `PAY_MODE_${code}` })),
    },
    {
      name: 'reference', label: 'BILL_PAY_REFERENCE', type: 'text', maxLength: 60,
      rules: [{ when: { field: 'mode', in: ['UPI', 'BANK', 'CHEQUE'] }, then: { required: true } }],
    },
    { name: 'note', label: 'RECEIPT_NOTE', type: 'text', maxLength: 200, required: payBack },
  ],
});
export const RECEIPT_LAYOUT: FormLayout = {
  sections: [{ columns: 6, fields: [{ name: 'partyId', span: 4 }, { name: 'phone', span: 2 }, 'amount', 'mode', { name: 'reference', span: 2 }, { name: 'note', span: 2 }] }],
};

/** What the customer owes, bill by bill, and how much of this receipt each one gets. */
export const OPEN_BILLS: GridDef = {
  entity: {
    name: 'udhaarOpenBill',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'ACCOUNT_DOC', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'doc', label: 'ACCOUNT_DOC', type: 'text', access: 'read' },
      { name: 'branchName', label: 'ACCOUNT_BRANCH', type: 'text', access: 'read' },
      { name: 'since', label: 'ACCOUNT_SINCE', type: 'date', access: 'read' },
      { name: 'days', label: 'ACCOUNT_DAYS', type: 'number', scale: 0, align: 'end', access: 'read' },
      money('amount', 'ACCOUNT_REST'),
      money('due', 'ACCOUNT_DUE'),
      { name: 'pay', label: 'RECEIPT_PAYS', type: 'number', scale: 2, min: 0, align: 'end' },
    ],
  },
  editable: true, allowAdd: false, allowDelete: false, paging: false, totals: false,
  columns: plain([
    { field: 'doc', width: 220 }, { field: 'branchName', width: 140 }, { field: 'since', width: 110 }, { field: 'days', width: 70 },
    { field: 'amount', width: 130 }, { field: 'due', width: 130 }, { field: 'pay', width: 140, editable: true },
  ]),
};

/** Why a receipt or an opening balance is taken back. */
export const CORRECT_FORM: EntityDef = {
  name: 'udhaarCorrect',
  rowKey: 'id',
  fields: [{ name: 'note', label: 'CASH_CORRECT_WHY', type: 'text', maxLength: 200, required: true }],
};
export const CORRECT_LAYOUT: FormLayout = { sections: [{ columns: 1, fields: ['note'] }] };

export const ACCOUNT_CUSTOMER: EntityDef = { name: 'udhaarCustomer', rowKey: 'partyId', fields: CUSTOMER_FIELDS };
export const ACCOUNT_CUSTOMER_LAYOUT: FormLayout = { sections: [{ columns: 6, fields: [{ name: 'partyId', span: 4 }, { name: 'phone', span: 2 }] }] };

export const ACCOUNT_LINES: GridDef = {
  entity: {
    name: 'udhaarAccountLine',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'ACCOUNT_DOC', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'day', label: 'BILLS_DATE', type: 'date' },
      { name: 'doc', label: 'ACCOUNT_DOC', type: 'text' },
      { name: 'branchName', label: 'ACCOUNT_BRANCH', type: 'text' },
      money('owed', 'ACCOUNT_OWED'),
      money('paid', 'ACCOUNT_PAID'),
      { name: 'balanceText', label: 'ACCOUNT_BALANCE', type: 'text', align: 'end' },
      { name: 'marks', label: 'CASH_NOTE', type: 'text' },
      { name: 'createdBy', label: 'CASH_BY', type: 'text' },
    ],
  },
  data: 'client', paging: false, totals: false,
  columns: plain([
    { field: 'day', width: 110 }, { field: 'doc', width: 260 }, { field: 'branchName', width: 130 }, { field: 'owed', width: 130 },
    { field: 'paid', width: 130 }, { field: 'balanceText', width: 160 }, { field: 'marks', width: 280 }, { field: 'createdBy', width: 130 },
  ]),
};

export const OPENING_FORM: EntityDef = {
  name: 'udhaarOpening',
  rowKey: 'partyId',
  fields: [
    {
      name: 'side', label: 'OPENING_SIDE', type: 'select', required: true, defaults: { add: 'OWES' },
      options: [{ code: 'OWES', label: 'OPENING_OWES' }, { code: 'ADVANCE', label: 'OPENING_ADVANCE' }],
    },
    { name: 'amount', label: 'RECEIPT_AMOUNT', type: 'number', scale: 2, min: 0, required: true, prefix: 'UNIT_INR' },
    {
      // Asked only for an advance, and 0 must be typed: cash counts for the limit of section 186, so it is never just left out.
      name: 'cash', label: 'OPENING_CASH', type: 'number', scale: 2, min: 0, prefix: 'UNIT_INR', hint: 'OPENING_CASH_HINT', access: 'hidden',
      rules: [{ when: { field: 'side', in: ['ADVANCE'] }, then: { access: 'edit', required: true } }],
    },
    { name: 'since', label: 'OPENING_SINCE', type: 'date', required: true, hint: 'OPENING_SINCE_HINT' },
    { name: 'note', label: 'CASH_NOTE', type: 'text', maxLength: 200 },
  ],
};
export const OPENING_LAYOUT: FormLayout = { sections: [{ columns: 5, fields: ['side', 'amount', 'cash', 'since', 'note'] }] };

export const OWING_FILTERS: EntityDef = {
  name: 'udhaarOwingFilter',
  rowKey: 'text',
  fields: [
    {
      name: 'side', label: 'OWING_SHOW', type: 'select', required: true, defaults: { add: 'OWES' },
      options: [{ code: 'OWES', label: 'OWING_SHOW_OWES' }, { code: 'CREDIT', label: 'OWING_SHOW_CREDIT' }],
    },
    { name: 'text', label: 'OWING_TEXT', type: 'text', maxLength: 100, hint: 'OWING_TEXT_HINT' },
    { name: 'minDays', label: 'OWING_AT_LEAST_DAYS', type: 'number', scale: 0, min: 0, max: 36500 },
  ],
};
export const OWING_FILTER_LAYOUT: FormLayout = { sections: [{ columns: 4, fields: ['side', { name: 'text', span: 2 }, 'minDays'] }] };

export const OWING_GRID: GridDef = {
  entity: {
    name: 'udhaarOwing',
    rowKey: 'partyId',
    fields: [
      { name: 'partyId', label: 'BILL_PARTY', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'name', label: 'BILL_PARTY', type: 'text' },
      { name: 'partyCode', label: 'OWING_CODE', type: 'text' },
      { name: 'phone', label: 'BILL_CUST_PHONE', type: 'text' },
      money('owes', 'OWING_OWES'),
      { name: 'since', label: 'ACCOUNT_SINCE', type: 'date' },
      { name: 'days', label: 'ACCOUNT_DAYS', type: 'number', scale: 0, align: 'end' },
      { name: 'lastPaid', label: 'OWING_LAST_PAID', type: 'date' },
    ],
  },
  data: 'server',
  paging: { sizes: [50, 100, 200] },
  totals: false, // the line above adds up every customer; a footer would add up only this page
  columns: plain([
    { field: 'name', width: 240, frozen: 'start' }, { field: 'partyCode', width: 110 }, { field: 'phone', width: 140 }, { field: 'owes', width: 140 },
    { field: 'since', width: 110 }, { field: 'days', width: 80 }, { field: 'lastPaid', width: 120 },
  ]),
};

/** The same list for customers with credit: only two headings differ. */
const CREDIT_LABELS: Record<string, string> = { owes: 'OWING_CREDIT', since: 'OPENING_SINCE' };
export const CREDIT_GRID: GridDef = {
  ...OWING_GRID,
  entity: { ...OWING_GRID.entity, fields: OWING_GRID.entity.fields.map((f) => ({ ...f, label: CREDIT_LABELS[f.name] ?? f.label })) },
};
