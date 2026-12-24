import { EntityDef, FormLayout, GridColumnDef, GridDef } from '@cf/ui/core';

/** A grid offers sorting and filtering unless told not to; the server only sorts, and only by the columns that say so. */
const plain = (columns: GridColumnDef[]): GridColumnDef[] => columns.map((c) => ({ sortable: false, filterable: false, ...c }));

/** Starting a count: the whole branch, or one category. */
export const COUNT_START: EntityDef = {
  name: 'countStart',
  rowKey: 'categoryId',
  fields: [
    {
      name: 'categoryId', label: 'COUNT_CATEGORY', type: 'lookup', storage: 'number', hint: 'COUNT_CATEGORY_HINT',
      lookup: { id: 'inventory.category', valueField: 'id', displayField: 'name', codeField: 'code', textField: 'categoryName' },
    },
    { name: 'categoryName', label: 'COUNT_CATEGORY', type: 'text', access: 'hidden' },
  ],
};
export const COUNT_START_LAYOUT: FormLayout = { sections: [{ columns: 3, fields: ['categoryId'] }] };

/** One row per count of this branch, newest first. Enter or a double click opens it. */
export const COUNTS_GRID: GridDef = {
  entity: {
    name: 'stockCount',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'COUNT_NO', type: 'number', scale: 0, access: 'read' },
      { name: 'startedAt', label: 'COUNT_STARTED_AT', type: 'text' },
      { name: 'category', label: 'COUNT_CATEGORY', type: 'text' },
      { name: 'status', label: 'COUNT_STATUS', type: 'text' },
      { name: 'startedBy', label: 'COUNT_STARTED_BY', type: 'text' },
      { name: 'endedAt', label: 'COUNT_ENDED_AT', type: 'text' },
      { name: 'endedBy', label: 'COUNT_ENDED_BY', type: 'text' },
      { name: 'missing', label: 'COUNT_GROUP_MISSING', type: 'number', scale: 0, align: 'end' },
      { name: 'toCheck', label: 'COUNT_GROUP_TO_CHECK', type: 'number', scale: 0, align: 'end' },
      { name: 'unexpected', label: 'COUNT_GROUP_UNEXPECTED', type: 'number', scale: 0, align: 'end' },
      { name: 'note', label: 'COUNT_NOTE', type: 'text' },
    ],
  },
  data: 'server',
  paging: { sizes: [50, 100, 200] },
  totals: false,
  columns: plain([
    { field: 'id', width: 80, frozen: 'start', sortable: true },
    { field: 'startedAt', width: 150, sortable: true },
    { field: 'category', width: 150 },
    { field: 'status', width: 110 },
    { field: 'startedBy', width: 140 },
    { field: 'endedAt', width: 150 },
    { field: 'endedBy', width: 140 },
    { field: 'missing', width: 90 },
    { field: 'toCheck', width: 90 },
    { field: 'unexpected', width: 100 },
    { field: 'note', width: 280 },
  ]),
};

/** The pieces of one group. Enter or a double click opens the piece. */
export const COUNT_PIECES_GRID: GridDef = {
  entity: {
    name: 'stockCountPiece',
    rowKey: 'code',
    fields: [
      { name: 'code', label: 'TAG_NO', type: 'text' },
      { name: 'categoryName', label: 'TAG_CATEGORY', type: 'text' },
      { name: 'purityCode', label: 'TAG_PURITY', type: 'text' },
      { name: 'grossWt', label: 'TAG_GROSS_WT', type: 'number', scale: 3, align: 'end' },
      { name: 'netWt', label: 'TAG_NET_WT', type: 'number', scale: 3, align: 'end' },
      { name: 'fineWt', label: 'TAG_FINE_WT', type: 'number', scale: 3, align: 'end' },
      { name: 'note', label: 'COUNT_NOTE', type: 'text' },
      { name: 'movement', label: 'COUNT_LAST_MOVEMENT', type: 'text' },
      { name: 'estimates', label: 'COUNT_ESTIMATES', type: 'text' },
      { name: 'scanned', label: 'COUNT_SCANNED_BY', type: 'text' },
    ],
  },
  data: 'server',
  paging: { sizes: [50, 100, 200] },
  totals: false,
  columns: plain([
    { field: 'code', width: 130, frozen: 'start', sortable: true },
    { field: 'categoryName', width: 120, sortable: true },
    { field: 'purityCode', width: 80, sortable: true },
    { field: 'grossWt', width: 95, sortable: true },
    { field: 'netWt', width: 95, sortable: true },
    { field: 'fineWt', width: 95, sortable: true },
    { field: 'note', width: 280 },
    { field: 'movement', width: 260 },
    { field: 'estimates', width: 300 },
    { field: 'scanned', width: 210 },
  ]),
};
