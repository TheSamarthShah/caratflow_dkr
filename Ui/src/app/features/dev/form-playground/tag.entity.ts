import { EntityDef, FormLayout } from '@cf/ui/core';

/** Hallmarked purities (%). Codes are numbers so the fineWt formula can use them directly. */
export const HALLMARK_PURITIES = [91.6, 75, 58.5];

/**
 * A mini document: a HEADER (who/when) and DETAILS (the piece), two cf-forms on one screen.
 * Each field is defined ONCE; layouts reference fields by name. Dev playground only.
 */
export const TAG_HEADER_ENTITY: EntityDef = {
  name: 'tagHeader',
  rowKey: 'id',
  rowVersion: 'rowVersion',
  fields: [
    { name: 'id', label: 'TAG_ID', type: 'number', key: 'auto', access: 'hidden' },
    { name: 'tagNo', label: 'TAG_NO', type: 'text', key: 'primary', required: true, maxLength: 20 },
    { name: 'tagDate', label: 'TAG_DATE', type: 'date', required: true },
    {
      // Stores the party id. Enter on an exact code/phone resolves directly; typing lists matches; F2 = full search.
      name: 'partyId', label: 'TAG_PARTY', type: 'lookup', storage: 'number', required: true, hint: 'TAG_PARTY_HINT',
      lookup: {
        id: 'party.supplier',
        valueField: 'id',
        displayField: 'name',
        codeField: 'code',
        map: { partyName: 'name', partyPhone: 'phone', stateCode: 'stateCode' },
        minChars: 2,
      },
    },
    // Filled by the same pick (trusted 'lookup' write), cleared when the party text is edited.
    { name: 'partyName', label: 'TAG_PARTY_NAME', type: 'text', access: 'hidden' },
    { name: 'partyPhone', label: 'TAG_PARTY_PHONE', type: 'text', access: 'read' },
    { name: 'stateCode', label: 'TAG_STATE_CODE', type: 'text', access: 'read' },
    {
      name: 'category', label: 'TAG_CATEGORY', type: 'radio', required: true, defaults: { add: 'GOLD' },
      options: [
        { code: 'GOLD', label: 'TAG_CATEGORY_GOLD' },
        { code: 'SILVER', label: 'TAG_CATEGORY_SILVER' },
        { code: 'DIAMOND', label: 'TAG_CATEGORY_DIAMOND' },
      ],
    },
    { name: 'rowVersion', label: 'TAG_ROW_VERSION', type: 'number', access: 'hidden' },
  ],
};

/** Header: at most 2 rows of fields (counter-screen rule, docs §6a). */
export const TAG_HEADER_LAYOUT: FormLayout = {
  sections: [
    { columns: 4, fields: ['tagNo', 'tagDate', { name: 'partyId', span: 2 }, 'partyPhone', 'stateCode', { name: 'category', span: 2 }] },
  ],
};

export const TAG_DETAILS_ENTITY: EntityDef = {
  name: 'tagDetails',
  rowKey: 'tagId',
  fields: [
    { name: 'tagId', label: 'TAG_ID', type: 'number', key: 'auto', access: 'hidden' },
    { name: 'grossWt', label: 'TAG_GROSS_WT', type: 'number', required: true, min: 0, precision: 10, scale: 3, serverName: 'gross_wt' },
    { name: 'stoneWt', label: 'TAG_STONE_WT', type: 'number', min: 0, precision: 10, scale: 3, defaults: { add: 0 } },
    // Calculated: read-only, rounded to `scale` (half away from zero). The server recomputes it on save.
    { name: 'netWt', label: 'TAG_NET_WT', type: 'number', access: 'read', scale: 3, formula: 'grossWt - stoneWt' },
    {
      name: 'purity', label: 'TAG_PURITY', type: 'select', required: true,
      options: [
        { code: 99.9, label: 'TAG_PURITY_999' },
        { code: 91.6, label: 'TAG_PURITY_916' },
        { code: 75, label: 'TAG_PURITY_750' },
        { code: 58.5, label: 'TAG_PURITY_585' },
      ],
    },
    { name: 'fineWt', label: 'TAG_FINE_WT', type: 'number', access: 'read', scale: 3, formula: 'netWt * purity / 100' },
    {
      name: 'huid', label: 'TAG_HUID', type: 'huid', storage: 'text', validators: ['huid'], hint: 'TAG_HUID_HINT',
      defaults: { copy: 'clear' }, // a HUID belongs to ONE piece: never copy it
      // The Rule lives on the TARGET field: HUID is required for hallmarked purities.
      rules: [{ when: { field: 'purity', in: HALLMARK_PURITIES }, then: { required: true } }],
    },
    {
      name: 'stoneTypes', label: 'TAG_STONE_TYPES', type: 'multiselect',
      options: [
        { code: 'DIA', label: 'TAG_STONE_DIAMOND' },
        { code: 'RUBY', label: 'TAG_STONE_RUBY' },
        { code: 'EMR', label: 'TAG_STONE_EMERALD' },
        { code: 'CZ', label: 'TAG_STONE_CZ' },
      ],
    },
    { name: 'costCode', label: 'TAG_COST_CODE', type: 'text', secret: true, maxLength: 12 },
    { name: 'receivedAt', label: 'TAG_RECEIVED_AT', type: 'datetime' },
    { name: 'remarks', label: 'TAG_REMARKS', type: 'textarea', maxLength: 500 },
  ],
};

export const TAG_DETAILS_LAYOUT: FormLayout = {
  columns: 2,
  sections: [
    { title: 'SECTION_WEIGHTS', columns: 2, fields: ['grossWt', 'stoneWt', 'netWt', 'purity', 'fineWt', 'huid'] },
    { title: 'SECTION_DETAILS', columns: 2, fields: ['stoneTypes', 'costCode', 'receivedAt', { name: 'remarks', span: 2 }] },
  ],
};
