import { EntityDef, FormLayout, GridDef, LookupDef } from '@cf/ui/core';

/**
 * Tag entry: one physical piece (header), its stones and its HUIDs. Each field is defined once; layouts and
 * grids reference fields by name. The server computes every weight and refuses different values, so the
 * calculated fields here are a preview that follows the same rounding (tag-weights.ts, C# TagWeights).
 */

/** Category: a pick brings its metal (it filters the purity lookup) and its default making. */
export const CATEGORY_LOOKUP: LookupDef = {
  id: 'inventory.category',
  valueField: 'id',
  displayField: 'name',
  codeField: 'code',
  textField: 'categoryName',
  map: { metalType: 'metalType', makingType: 'defaultMakingType', makingValue: 'defaultMakingValue' },
};

/** Purity of the category's metal only (dependent lookup: the server filters by metalType). */
export const PURITY_LOOKUP: LookupDef = {
  id: 'purity',
  valueField: 'id',
  displayField: 'code',
  codeField: 'code',
  textField: 'purityCode',
  map: { touchPercent: 'touchPercent' },
  params: { metalType: 'metalType' },
};

export const SUPPLIER_LOOKUP: LookupDef = {
  id: 'party.supplier',
  valueField: 'id',
  displayField: 'name',
  codeField: 'partyCode',
  textField: 'supplierName',
  minChars: 2,
};

/** Fields "Save and next" keeps for the next piece (the same tray of rings: same category, purity, supplier). */
export const KEEP_ON_NEXT = [
  'categoryId', 'categoryName', 'metalType', 'purityId', 'purityCode', 'touchPercent',
  'makingType', 'makingValue', 'supplierId', 'supplierName', 'receivedOn',
] as const;

export const TAG_ENTITY: EntityDef = {
  name: 'tag',
  rowKey: 'id',
  rowVersion: 'rowVersion',
  fields: [
    { name: 'id', label: 'TAG_ID', type: 'number', key: 'auto', access: 'hidden' },
    { name: 'tagNo', label: 'TAG_NO', type: 'text', access: 'read', modes: { Add: 'hidden', Copy: 'hidden' } },
    // A select, read only, so the stored code is shown in words (its formatter shows the option's text).
    {
      name: 'status', label: 'TAG_STATUS', type: 'select', access: 'read', modes: { Add: 'hidden', Copy: 'hidden' },
      options: [
        { code: 'IN_STOCK', label: 'TAG_STATUS_IN_STOCK' },
        { code: 'SOLD', label: 'TAG_STATUS_SOLD' },
        { code: 'REMOVED', label: 'TAG_STATUS_REMOVED' },
        { code: 'SENT_BACK', label: 'TAG_STATUS_SENT_BACK' },
      ],
    },
    { name: 'categoryId', label: 'TAG_CATEGORY', type: 'lookup', storage: 'number', required: true, lookup: CATEGORY_LOOKUP },
    { name: 'categoryName', label: 'TAG_CATEGORY', type: 'text', access: 'hidden' },
    { name: 'metalType', label: 'TAG_METAL', type: 'text', access: 'hidden' },
    {
      name: 'purityId', label: 'TAG_PURITY', type: 'lookup', storage: 'number', required: true, lookup: PURITY_LOOKUP,
      hint: 'TAG_PURITY_HINT',
    },
    { name: 'purityCode', label: 'TAG_PURITY', type: 'text', access: 'hidden' },
    { name: 'touchPercent', label: 'TAG_TOUCH', type: 'number', access: 'read', scale: 3, suffix: 'UNIT_PERCENT', align: 'end' },
    {
      name: 'grossWt', label: 'TAG_GROSS_WT', type: 'number', required: true, min: 0, precision: 12, scale: 3,
      suffix: 'UNIT_G', align: 'end',
    },
    // Sum of the stone lines' grams: the screen writes it (source 'system') from the stones grid.
    { name: 'stoneWt', label: 'TAG_STONE_WT', type: 'number', access: 'read', scale: 3, suffix: 'UNIT_G', align: 'end', defaults: { add: 0 } },
    // Calculated: read-only, rounded to `scale` half away from zero. The server recomputes and checks them.
    { name: 'netWt', label: 'TAG_NET_WT', type: 'number', access: 'read', scale: 3, suffix: 'UNIT_G', align: 'end', formula: 'grossWt - stoneWt' },
    { name: 'fineWt', label: 'TAG_FINE_WT', type: 'number', access: 'read', scale: 3, suffix: 'UNIT_G', align: 'end', formula: 'netWt * touchPercent / 100' },
    {
      name: 'makingType', label: 'TAG_MAKING_TYPE', type: 'select', required: true,
      options: [
        { code: 'PER_GRAM', label: 'MAKING_PER_GRAM' },
        { code: 'PERCENT', label: 'MAKING_PERCENT' },
        { code: 'FIXED', label: 'MAKING_FIXED' },
      ],
    },
    { name: 'makingValue', label: 'TAG_MAKING_VALUE', type: 'number', required: true, min: 0, precision: 14, scale: 4, align: 'end' },
    { name: 'supplierId', label: 'TAG_SUPPLIER', type: 'lookup', storage: 'number', lookup: SUPPLIER_LOOKUP },
    { name: 'supplierName', label: 'TAG_SUPPLIER', type: 'text', access: 'hidden' },
    // Hidden for users without stock.viewCost (the screen caps it; the API never sends it to them anyway).
    // secret: never written to a local draft.
    { name: 'costAmount', label: 'TAG_COST', type: 'number', min: 0, precision: 14, scale: 2, prefix: 'UNIT_INR', align: 'end', secret: true },
    { name: 'receivedOn', label: 'TAG_RECEIVED_ON', type: 'date', required: true },
    { name: 'remarks', label: 'TAG_REMARKS', type: 'textarea', maxLength: 500 },
    { name: 'rowVersion', label: 'ROW_VERSION', type: 'number', access: 'hidden' },
  ],
};

/** Weighing first (what the counter types fastest), then pricing and paperwork. */
export const TAG_LAYOUT: FormLayout = {
  sections: [
    { title: 'TAG_SECTION_PIECE', columns: 4, fields: [
      { name: 'categoryId', span: 2 }, 'purityId', 'touchPercent',
      'grossWt', 'stoneWt', 'netWt', 'fineWt',
    ] },
    { title: 'TAG_SECTION_DETAILS', columns: 4, fields: [
      'makingType', 'makingValue', { name: 'supplierId', span: 2 },
      'costAmount', 'receivedOn', 'tagNo', 'status',
      { name: 'remarks', span: 4 },
    ] },
  ],
};

export const STONE_TYPE_LOOKUP: LookupDef = {
  id: 'inventory.stoneType',
  valueField: 'id',
  displayField: 'name',
  codeField: 'code',
  textField: 'stoneTypeName',
  map: { weightUnit: 'defaultUnit', rate: 'defaultRate' },
};

export const STONE_GRID: GridDef = {
  entity: {
    name: 'tagStone',
    rowKey: 'id',
    rowVersion: 'rowVersion',
    fields: [
      { name: 'id', label: 'TAG_STONE_ID', type: 'number', key: 'auto' },
      { name: 'stoneTypeId', label: 'TAG_STONE_TYPE', type: 'lookup', storage: 'number', required: true, lookup: STONE_TYPE_LOOKUP },
      { name: 'stoneTypeName', label: 'TAG_STONE_TYPE', type: 'text', access: 'hidden' },
      { name: 'pieces', label: 'TAG_STONE_PIECES', type: 'number', required: true, min: 1, scale: 0, defaults: { add: 1 } },
      { name: 'weight', label: 'TAG_STONE_WEIGHT', type: 'number', required: true, min: 0, precision: 12, scale: 3 },
      {
        name: 'weightUnit', label: 'TAG_STONE_UNIT', type: 'select', required: true, defaults: { add: 'CT' },
        options: [{ code: 'CT', label: 'UNIT_CARAT' }, { code: 'G', label: 'UNIT_GRAM' }],
      },
      // Grams of the line, rounded per line: written by the screen (no unit branch in formulas).
      { name: 'weightG', label: 'TAG_STONE_GRAMS', type: 'number', access: 'read', scale: 3 },
      { name: 'rate', label: 'TAG_STONE_RATE', type: 'number', min: 0, precision: 12, scale: 4 },
      // With a rate the screen fills it (weight × rate); without one it is typed in.
      { name: 'amount', label: 'TAG_STONE_AMOUNT', type: 'number', min: 0, precision: 14, scale: 2, defaults: { add: 0 } },
      { name: 'rowVersion', label: 'ROW_VERSION', type: 'number', access: 'hidden' },
    ],
  },
  editable: true,
  paging: false,
  showRowNumbers: true,
  totals: true,
  columns: [
    { field: 'stoneTypeId', editable: true, width: 170 },
    { field: 'pieces', editable: true, width: 70, summary: 'sum' },
    { field: 'weight', editable: true, width: 90 },
    { field: 'weightUnit', editable: true, width: 70 },
    { field: 'weightG', width: 90, summary: 'sum' },
    { field: 'rate', editable: true, width: 110 },
    { field: 'amount', editable: true, width: 110, summary: 'sum' },
  ],
};

export const HUID_GRID: GridDef = {
  entity: {
    name: 'tagHuid',
    rowKey: 'id',
    rowVersion: 'rowVersion',
    fields: [
      { name: 'id', label: 'TAG_HUID_ID', type: 'number', key: 'auto' },
      // Format only (6 letters / digits). Whether a piece needs one is not encoded: a missing HUID is a warning.
      { name: 'huid', label: 'TAG_HUID', type: 'huid', storage: 'text', required: true, validators: ['huid'] },
      { name: 'rowVersion', label: 'ROW_VERSION', type: 'number', access: 'hidden' },
    ],
  },
  editable: true,
  paging: false,
  showRowNumbers: true,
  columns: [{ field: 'huid', editable: true, width: 140 }],
};

/** Remove / transfer panel of an IN_STOCK tag (not part of the save). */
export const TAG_MOVE_ENTITY: EntityDef = {
  name: 'tagMove',
  rowKey: 'id',
  fields: [
    { name: 'id', label: 'TAG_ID', type: 'number', key: 'auto', access: 'hidden' },
    { name: 'reason', label: 'TAG_REMOVE_REASON', type: 'text', maxLength: 200, hint: 'TAG_REMOVE_REASON_HINT' },
    {
      name: 'toBranchId', label: 'TAG_TRANSFER_TO', type: 'lookup', storage: 'number',
      lookup: { id: 'branch', valueField: 'id', displayField: 'name', codeField: 'code', textField: 'toBranchName' },
    },
    { name: 'toBranchName', label: 'TAG_TRANSFER_TO', type: 'text', access: 'hidden' },
  ],
};

export const TAG_MOVE_LAYOUT: FormLayout = { sections: [{ columns: 2, fields: ['reason', 'toBranchId'] }] };
