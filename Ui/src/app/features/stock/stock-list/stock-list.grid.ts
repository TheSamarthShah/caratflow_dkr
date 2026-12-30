import { GridDef } from '@cf/ui/core';

/**
 * The stock list: one row per tag of this branch, filtered, sorted and paged by the server (GridQuery →
 * POST api/stock/tags/list). Cost is in the definition but capped hidden for users without stock.viewCost;
 * the API never sends it to them and refuses a sort or filter on it.
 */
export const STOCK_GRID: GridDef = {
  entity: {
    name: 'stockTag',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'TAG_ID', type: 'number', key: 'auto', access: 'hidden' },
      { name: 'tagNo', label: 'TAG_NO', type: 'text' },
      { name: 'categoryName', label: 'TAG_CATEGORY', type: 'text' },
      { name: 'purityCode', label: 'TAG_PURITY', type: 'text' },
      { name: 'grossWt', label: 'TAG_GROSS_WT', type: 'number', scale: 3, align: 'end' },
      { name: 'stoneWt', label: 'TAG_STONE_WT', type: 'number', scale: 3, align: 'end' },
      { name: 'netWt', label: 'TAG_NET_WT', type: 'number', scale: 3, align: 'end' },
      { name: 'fineWt', label: 'TAG_FINE_WT', type: 'number', scale: 3, align: 'end' },
      {
        name: 'makingType', label: 'TAG_MAKING_TYPE', type: 'select',
        options: [
          { code: 'PER_GRAM', label: 'MAKING_PER_GRAM' },
          { code: 'PERCENT', label: 'MAKING_PERCENT' },
          { code: 'FIXED', label: 'MAKING_FIXED' },
        ],
      },
      { name: 'makingValue', label: 'TAG_MAKING_VALUE', type: 'number', scale: 4, align: 'end' },
      { name: 'huids', label: 'TAG_HUIDS', type: 'text' },
      { name: 'supplierName', label: 'TAG_SUPPLIER', type: 'text' },
      { name: 'costAmount', label: 'TAG_COST', type: 'number', scale: 2, align: 'end' },
      {
        name: 'status', label: 'TAG_STATUS', type: 'select',
        options: [
          { code: 'IN_STOCK', label: 'TAG_STATUS_IN_STOCK' },
          { code: 'SOLD', label: 'TAG_STATUS_SOLD' },
          { code: 'REMOVED', label: 'TAG_STATUS_REMOVED' },
          { code: 'SENT_BACK', label: 'TAG_STATUS_SENT_BACK' },
        ],
      },
      { name: 'receivedOn', label: 'TAG_RECEIVED_ON', type: 'date' },
    ],
  },
  data: 'server',
  paging: { sizes: [50, 100, 200] },
  // The per-purity strip shows the totals: fine weight of different purities must not be added up.
  totals: false,
  columns: [
    { field: 'tagNo', width: 110, frozen: 'start', sortable: true, filterable: true },
    { field: 'categoryName', width: 140, sortable: true, filterable: true },
    { field: 'purityCode', width: 90, sortable: true, filterable: true },
    { field: 'grossWt', width: 100, sortable: true, filterable: true },
    { field: 'stoneWt', width: 90, sortable: true },
    { field: 'netWt', width: 100, sortable: true, filterable: true },
    { field: 'fineWt', width: 100, sortable: true },
    { field: 'makingType', width: 100, filterable: true },
    { field: 'makingValue', width: 100, sortable: true },
    { field: 'huids', width: 140, filterable: true },
    { field: 'supplierName', width: 160, sortable: true, filterable: true },
    { field: 'costAmount', width: 110, sortable: true },
    { field: 'status', width: 100, sortable: true, filterable: true },
    { field: 'receivedOn', width: 110, sortable: true, filterable: true },
  ],
};
