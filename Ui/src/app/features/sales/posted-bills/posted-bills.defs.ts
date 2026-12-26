import { EntityDef, FormLayout, GridDef } from '@cf/ui/core';

const STATUS_OPTIONS = [
  { code: 'POSTED', label: 'BILLS_STATUS_POSTED' },
  { code: 'VOID', label: 'BILLS_STATUS_VOID' },
];

/**
 * The list's filters (C# InvoiceListRequest). Blank dates mean "today" on the server, and stay blank in the saved
 * state, so a list left open overnight shows the new day. With a customer or phone and BOTH dates blank, the server
 * searches the last 366 days instead (a customer back with last month's bill); the sums strip shows the dates used.
 * A bill number, tag or HUID searches every date.
 */
export const BILLS_FILTERS: EntityDef = {
  name: 'postedBillsFilter',
  rowKey: 'number', // required by EntityDef; a filter form has no rows
  fields: [
    { name: 'number', label: 'BILLS_NUMBER', type: 'text', maxLength: 30, hint: 'BILLS_NUMBER_HINT' },
    { name: 'customer', label: 'BILLS_CUSTOMER', type: 'text', maxLength: 100 },
    { name: 'phone', label: 'BILLS_PHONE', type: 'text', maxLength: 20 },
    { name: 'status', label: 'BILLS_STATUS', type: 'select', options: STATUS_OPTIONS },
    { name: 'tagNo', label: 'BILLS_TAG', type: 'text', maxLength: 30 },
    { name: 'huid', label: 'BILLS_HUID', type: 'text', maxLength: 6 },
    { name: 'from', label: 'BILLS_FROM', type: 'date' },
    { name: 'to', label: 'BILLS_TO', type: 'date' },
  ],
};

/** Bill no. first: finding one bill is the common errand at the counter. */
export const BILLS_FILTER_LAYOUT: FormLayout = {
  sections: [{ columns: 4, fields: ['number', 'customer', 'phone', 'status', 'tagNo', 'huid', 'from', 'to'] }],
};

/**
 * One row per POSTED or VOID bill of this branch, sorted and paged by the server (POST api/sales/invoices/list).
 * Read-only: Enter or a double click opens the bill. The filters are the form above, not column filters.
 */
export const BILLS_GRID: GridDef = {
  entity: {
    name: 'postedBill',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'BILLS_NUMBER', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'invoiceNo', label: 'BILLS_NUMBER', type: 'text' },
      { name: 'invoiceDate', label: 'BILLS_DATE', type: 'date' },
      { name: 'custName', label: 'BILLS_CUSTOMER', type: 'text' },
      { name: 'custPhone', label: 'BILLS_PHONE', type: 'text' },
      { name: 'items', label: 'BILLS_ITEMS', type: 'number', align: 'end' },
      { name: 'netPayable', label: 'BILLS_NET', type: 'number', scale: 2, align: 'end' },
      { name: 'due', label: 'BILLS_DUE', type: 'number', scale: 2, align: 'end' },
      { name: 'paymentModes', label: 'BILLS_MODES', type: 'text' },
      { name: 'status', label: 'BILLS_STATUS', type: 'select', options: STATUS_OPTIONS },
      { name: 'postedBy', label: 'BILLS_POSTED_BY', type: 'text' },
      { name: 'voidedAt', label: 'BILLS_VOIDED_AT', type: 'datetime' },
      { name: 'voidedBy', label: 'BILLS_VOIDED_BY', type: 'text' },
      { name: 'voidReason', label: 'BILLS_VOID_REASON', type: 'text' },
      // The owner's two signals, as words (posted-bills.ts voidNote).
      { name: 'voidNote', label: 'BILLS_VOID_NOTE', type: 'text' },
    ],
  },
  data: 'server',
  paging: { sizes: [50, 100, 200] },
  // The strip above shows the sums of the whole filter; a footer would add up only this page.
  totals: false,
  columns: [
    { field: 'invoiceNo', width: 160, frozen: 'start', sortable: true },
    { field: 'invoiceDate', width: 110, sortable: true },
    { field: 'custName', width: 200, sortable: true },
    { field: 'custPhone', width: 130 },
    { field: 'items', width: 70 },
    { field: 'netPayable', width: 130, sortable: true },
    { field: 'due', width: 120 },
    { field: 'paymentModes', width: 160 },
    { field: 'status', width: 100, sortable: true },
    { field: 'postedBy', width: 140 },
    { field: 'voidedAt', width: 150 },
    { field: 'voidedBy', width: 140 },
    { field: 'voidReason', width: 220 },
    { field: 'voidNote', width: 240 },
  ],
};
