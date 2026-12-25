import { GridColumnDef, GridDef } from '@cf/ui/core';

/** A grid offers sorting and filtering unless told not to. */
const plain = (columns: GridColumnDef[]): GridColumnDef[] => columns.map((c) => ({ sortable: false, filterable: false, ...c }));

/** The problems of a check. All of them are in the browser, so the grid sorts and filters by itself. */
export const IMPORT_PROBLEMS_GRID: GridDef = {
  entity: {
    name: 'importProblem',
    rowKey: 'n',
    fields: [
      { name: 'n', label: 'IMPORT_NO', type: 'number', scale: 0, access: 'hidden' },
      { name: 'row', label: 'IMPORT_ROW', type: 'number', scale: 0, align: 'end' },
      { name: 'column', label: 'IMPORT_COLUMN', type: 'text' },
      { name: 'value', label: 'IMPORT_VALUE', type: 'text' },
      { name: 'text', label: 'IMPORT_PROBLEM', type: 'text' },
    ],
  },
  data: 'client',
  paging: { sizes: [50, 100, 200] },
  totals: false,
  columns: [
    { field: 'row', width: 80, frozen: 'start' },
    { field: 'column', width: 140 },
    { field: 'value', width: 180 },
    { field: 'text', width: 640 },
  ],
};

/** Past imports of this branch, newest first. Enter or a double click shows the pieces. */
export const IMPORTS_GRID: GridDef = {
  entity: {
    name: 'stockImport',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'IMPORT_NO', type: 'number', scale: 0 },
      { name: 'at', label: 'IMPORT_AT', type: 'text' },
      { name: 'createdBy', label: 'IMPORT_BY', type: 'text' },
      { name: 'pieces', label: 'IMPORT_PIECES', type: 'number', scale: 0, align: 'end' },
      { name: 'fileName', label: 'IMPORT_FILE', type: 'text' },
    ],
  },
  data: 'server',
  paging: { sizes: [50, 100, 200] },
  totals: false,
  columns: plain([
    { field: 'id', width: 80, frozen: 'start' },
    { field: 'at', width: 150 },
    { field: 'createdBy', width: 160 },
    { field: 'pieces', width: 100 },
    { field: 'fileName', width: 360 },
  ]),
};

/** The pieces one import brought in. Enter or a double click opens the piece. */
export const IMPORT_PIECES_GRID: GridDef = {
  entity: {
    name: 'stockImportPiece',
    rowKey: 'tagNo',
    fields: [
      { name: 'tagNo', label: 'TAG_NO', type: 'text' },
      { name: 'categoryName', label: 'TAG_CATEGORY', type: 'text' },
      { name: 'purityCode', label: 'TAG_PURITY', type: 'text' },
      { name: 'grossWt', label: 'TAG_GROSS_WT', type: 'number', scale: 3, align: 'end' },
      { name: 'netWt', label: 'TAG_NET_WT', type: 'number', scale: 3, align: 'end' },
      { name: 'fineWt', label: 'TAG_FINE_WT', type: 'number', scale: 3, align: 'end' },
      { name: 'statusText', label: 'IMPORT_STATUS_NOW', type: 'text' },
    ],
  },
  data: 'server',
  paging: { sizes: [50, 100, 200] },
  totals: false,
  columns: plain([
    { field: 'tagNo', width: 180, frozen: 'start', sortable: true },
    { field: 'categoryName', width: 160, sortable: true },
    { field: 'purityCode', width: 90, sortable: true },
    { field: 'grossWt', width: 100, sortable: true },
    { field: 'netWt', width: 100 },
    { field: 'fineWt', width: 100 },
    { field: 'statusText', width: 160 },
  ]),
};
