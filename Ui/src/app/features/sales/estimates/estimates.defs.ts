import { EntityDef, FormLayout, GridDef } from '@cf/ui/core';

const STATUS_OPTIONS = ['OPEN', 'PART_SOLD', 'SOLD', 'EXPIRED'].map((code) => ({ code, label: `ESTIMATE_STATUS_${code}` }));

/**
 * The list's filters (C# EstimateListRequest). Blank dates mean today on the server; with a customer, a phone or "never
 * billed" and both dates blank it searches the last 366 days. An estimate number or a tag searches every date.
 */
export const ESTIMATES_FILTERS: EntityDef = {
  name: 'estimatesFilter',
  rowKey: 'number', // required by EntityDef; a filter form has no rows
  fields: [
    { name: 'number', label: 'ESTIMATE_NUMBER', type: 'text', maxLength: 30, hint: 'ESTIMATE_NUMBER_HINT' },
    { name: 'customer', label: 'BILLS_CUSTOMER', type: 'text', maxLength: 100 },
    { name: 'phone', label: 'BILLS_PHONE', type: 'text', maxLength: 20 },
    { name: 'tagNo', label: 'BILLS_TAG', type: 'text', maxLength: 30 },
    { name: 'status', label: 'BILLS_STATUS', type: 'select', options: STATUS_OPTIONS },
    { name: 'from', label: 'BILLS_FROM', type: 'date' },
    { name: 'to', label: 'BILLS_TO', type: 'date' },
    { name: 'neverBilled', label: 'ESTIMATES_NEVER_BILLED', type: 'checkbox' },
  ],
};

export const ESTIMATES_FILTER_LAYOUT: FormLayout = {
  sections: [{ columns: 4, fields: ['number', 'customer', 'phone', 'tagNo', 'status', 'from', 'to', 'neverBilled'] }],
};

/** One row per estimate of this branch, sorted and paged by the server. Enter or a double click opens it. */
export const ESTIMATES_GRID: GridDef = {
  entity: {
    name: 'estimate',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'ESTIMATE_NUMBER', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'estimateNo', label: 'ESTIMATE_NUMBER', type: 'text' },
      { name: 'estimateDate', label: 'ESTIMATE_DATE', type: 'date' },
      { name: 'validUntil', label: 'ESTIMATE_VALID_UNTIL', type: 'date' },
      { name: 'custName', label: 'BILLS_CUSTOMER', type: 'text' },
      { name: 'custPhone', label: 'BILLS_PHONE', type: 'text' },
      { name: 'netPayable', label: 'ESTIMATE_PRICE', type: 'number', scale: 2, align: 'end' },
      { name: 'status', label: 'BILLS_STATUS', type: 'select', options: STATUS_OPTIONS },
      { name: 'billed', label: 'ESTIMATES_PIECES_BILLED', type: 'text' },
      { name: 'billNos', label: 'ESTIMATE_BILLS', type: 'text' },
      { name: 'note', label: 'BILLS_VOID_NOTE', type: 'text' },
      { name: 'createdBy', label: 'ESTIMATE_BY', type: 'text' },
    ],
  },
  data: 'server',
  paging: { sizes: [50, 100, 200] },
  totals: false,
  // The server filters by the form above (EstimateListRequest), not by column: no column filters.
  columns: [
    { field: 'estimateNo', width: 170, filterable: false, frozen: 'start', sortable: true },
    { field: 'estimateDate', width: 110, filterable: false, sortable: true },
    { field: 'validUntil', width: 110, filterable: false },
    { field: 'custName', width: 190, filterable: false, sortable: true },
    { field: 'custPhone', width: 130, filterable: false },
    { field: 'netPayable', width: 130, filterable: false, sortable: true },
    { field: 'status', width: 100, filterable: false },
    { field: 'billed', width: 110, filterable: false },
    { field: 'billNos', width: 180, filterable: false },
    { field: 'note', width: 240, filterable: false },
    { field: 'createdBy', width: 140, filterable: false },
  ],
};
