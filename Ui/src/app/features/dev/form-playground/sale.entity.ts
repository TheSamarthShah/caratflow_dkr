import { EntityDef, FormLayout, GridDef, LookupDef } from '@cf/ui/core';

/**
 * The sale playground's own definitions (a mini sales bill). Nothing here is shared with the tag
 * playground: a sale picks a CUSTOMER (not a supplier) and its lines pick stock TAGS.
 * Each field is defined once; the layout and the grid reference fields by name. Dev playground only.
 */

/** Customer: exact code or phone + Enter resolves directly; the same pick fills name and phone. */
export const CUSTOMER_LOOKUP: LookupDef = {
  id: 'party.customer',
  valueField: 'id',
  displayField: 'name',
  codeField: 'code',
  map: { customerName: 'name', customerPhone: 'phone' },
  minChars: 2,
};

/** Stock tag: scanning the tag no resolves it; the pick copies the tag's weights and purity onto the line. */
export const SALE_TAG_LOOKUP: LookupDef = {
  id: 'item.tag',
  valueField: 'id',
  displayField: 'tagNo',
  codeField: 'tagNo',
  textField: 'tagNo',
  map: { tagNo: 'tagNo', grossWt: 'grossWt', stoneWt: 'stoneWt', purity: 'purity' },
};

/** Totals the screen writes into the header (the server recomputes them on save). */
export const SALE_TOTAL_FIELDS = ['netWt', 'fineWt', 'amount'] as const;

export const SALE_HEADER_ENTITY: EntityDef = {
  name: 'saleHeader',
  rowKey: 'id',
  rowVersion: 'rowVersion',
  fields: [
    { name: 'id', label: 'SALE_BILL_ID', type: 'number', key: 'auto', access: 'hidden' },
    {
      name: 'customerId', label: 'SALE_CUSTOMER', type: 'lookup', storage: 'number', required: true,
      lookup: CUSTOMER_LOOKUP,
    },
    // Filled by the customer pick (trusted 'lookup' write), cleared when the customer text is edited.
    { name: 'customerName', label: 'SALE_CUSTOMER', type: 'text', access: 'hidden' },
    { name: 'customerPhone', label: 'SALE_PHONE', type: 'text', access: 'read' },
    { name: 'billDate', label: 'SALE_BILL_DATE', type: 'date', required: true },
    // Rate per gram: money-per-gram scale (D5 stores rates at 4; the counter types 2).
    { name: 'rate', label: 'SALE_RATE', type: 'number', scale: 2, min: 0, required: true, prefix: 'UNIT_INR', suffix: 'UNIT_PER_G' },
    // Totals: read-only, shown in the totals rail (not in the header layout).
    { name: 'netWt', label: 'SALE_NET_WT', type: 'number', scale: 3, access: 'read' },
    { name: 'fineWt', label: 'SALE_FINE_WT', type: 'number', scale: 3, access: 'read' },
    { name: 'amount', label: 'SALE_AMOUNT', type: 'number', scale: 2, access: 'read' },
    { name: 'rowVersion', label: 'SALE_ROW_VERSION', type: 'number', access: 'hidden' },
  ],
};

/** Document header: at most 2 rows of fields (counter-screen rule). */
export const SALE_HEADER_LAYOUT: FormLayout = {
  sections: [{ columns: 6, fields: [{ name: 'customerId', span: 2 }, 'customerPhone', 'billDate', { name: 'rate', span: 2 }] }],
};

export const SALE_LINES: GridDef = {
  entity: {
    name: 'SALE_LINES',
    rowKey: 'id',
    rowVersion: 'rowVersion',
    fields: [
      { name: 'id', label: 'SALE_LINE_ID', type: 'number', key: 'auto' },
      { name: 'tagId', label: 'SALE_TAG_NO', type: 'lookup', storage: 'number', required: true, lookup: SALE_TAG_LOOKUP },
      { name: 'tagNo', label: 'SALE_TAG_NO', type: 'text', access: 'hidden' },
      { name: 'grossWt', label: 'SALE_GROSS_WT', type: 'number', scale: 3, min: 0, required: true },
      { name: 'stoneWt', label: 'SALE_STONE_WT', type: 'number', scale: 3, min: 0, defaults: { add: 0 } },
      // Calculated: read-only, rounded to `scale` (half away from zero). The server recomputes them.
      { name: 'netWt', label: 'SALE_NET_WT', type: 'number', scale: 3, access: 'read', formula: 'grossWt - stoneWt' },
      {
        name: 'purity', label: 'SALE_PURITY', type: 'select', required: true,
        options: [
          { code: 99.9, label: 'SALE_PURITY_999' },
          { code: 91.6, label: 'SALE_PURITY_916' },
          { code: 75, label: 'SALE_PURITY_750' },
        ],
      },
      { name: 'fineWt', label: 'SALE_FINE_WT', type: 'number', scale: 3, access: 'read', formula: 'netWt * purity / 100' },
      { name: 'makingCharge', label: 'SALE_MAKING', type: 'number', scale: 2, min: 0, defaults: { add: 0 } },
      // ctx_rate = the header's rate, passed to the grid as `context` (docs §6a).
      { name: 'amount', label: 'SALE_AMOUNT', type: 'number', scale: 2, access: 'read', formula: 'netWt * ctx_rate + makingCharge' },
    ],
  },
  editable: true,
  paging: false,
  showRowNumbers: true,
  totals: true,
  columns: [
    { field: 'tagId', editable: true, frozen: 'start' },
    { field: 'grossWt', editable: true, summary: 'sum' },
    { field: 'stoneWt', editable: true, summary: 'sum' },
    { field: 'netWt', summary: 'sum' },
    { field: 'purity', editable: true },
    { field: 'fineWt', summary: 'sum' },
    { field: 'makingCharge', editable: true, summary: 'sum' },
    { field: 'amount', summary: 'sum' },
  ],
};
