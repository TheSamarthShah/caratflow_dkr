import { EntityDef, FieldDef, FormLayout, GridDef, LookupDef, Option } from '@cf/ui/core';
import partyEntity from '../../masters/party/party.entity.json';

/**
 * The bill's fields. Every read-only number here is written by the screen from the server's answer; there is no
 * `formula` on purpose (no money or weight maths in the browser, D18).
 */

/** The GST state list of the party master: one list, not two. */
const STATES = (partyEntity.fields as FieldDef[]).find((f) => f.name === 'stateCode')!.options as Option[];

/** Exact code or phone + Enter picks the customer directly. */
export const CUSTOMER_LOOKUP: LookupDef = {
  id: 'party.customer', valueField: 'id', displayField: 'name', codeField: 'partyCode', minChars: 2,
  // Its own text field: without it the party box would show custName, so a walk-in would look like a customer on file.
  textField: 'partyName',
  map: { custName: 'name', custPhone: 'phone', custStateCode: 'stateCode', custGstin: 'gstin' },
};

/** With a party picked, its own record decides these (the server reads it), so they are locked. */
const lockedByParty: Pick<FieldDef, 'rules'> = { rules: [{ when: { field: 'partyId', empty: false }, then: { access: 'read' } }] };

export const BILL_CUSTOMER: EntityDef = {
  name: 'BILL_CUSTOMER',
  rowKey: 'partyId',
  fields: [
    { name: 'partyId', label: 'BILL_PARTY', type: 'lookup', storage: 'number', lookup: CUSTOMER_LOOKUP, hint: 'BILL_PARTY_HINT' },
    { name: 'partyName', label: 'BILL_PARTY', type: 'text', access: 'hidden' },
    { name: 'custName', label: 'BILL_CUST_NAME', type: 'text', maxLength: 200, ...lockedByParty },
    { name: 'custPhone', label: 'BILL_CUST_PHONE', type: 'text', maxLength: 20, hint: 'BILL_CUST_PHONE_HINT', ...lockedByParty },
    { name: 'custAddress', label: 'BILL_CUST_ADDRESS', type: 'text', maxLength: 500, ...lockedByParty },
    { name: 'custStateCode', label: 'BILL_CUST_STATE', type: 'select', options: STATES, ...lockedByParty },
    { name: 'custGstin', label: 'BILL_CUST_GSTIN', type: 'text', access: 'read' },
  ],
};

export const BILL_CUSTOMER_LAYOUT: FormLayout = {
  sections: [{
    columns: 6,
    fields: [
      { name: 'partyId', span: 2 }, { name: 'custName', span: 2 }, { name: 'custPhone', span: 2 },
      { name: 'custAddress', span: 3 }, { name: 'custStateCode', span: 2 }, 'custGstin',
    ],
  }],
};

const readNumber = (name: string, label: string, scale: number): FieldDef => ({ name, label, type: 'number', scale, access: 'read' });
/** Rows keep the order they were entered in, so no column sorts or filters. */
const column = (field: string, width?: number, editable = false) => ({ field, width, editable, sortable: false, filterable: false });

export const BILL_LINES: GridDef = {
  entity: {
    name: 'BILL_LINES',
    rowKey: 'tagId',
    fields: [
      { name: 'tagId', label: 'BILL_TAG', type: 'number', access: 'hidden' },
      { name: 'tagRowVersion', label: 'BILL_TAG', type: 'number', access: 'hidden' },
      { name: 'tagNo', label: 'BILL_TAG', type: 'text', access: 'read' },
      { name: 'purityCode', label: 'BILL_PURITY', type: 'text', access: 'read' },
      readNumber('grossWt', 'BILL_GROSS_WT', 3),
      readNumber('stoneWt', 'BILL_STONE_WT', 3),
      readNumber('netWt', 'BILL_NET_WT', 3),
      readNumber('ratePerGram', 'BILL_RATE', 2),
      readNumber('makingAmount', 'BILL_MAKING', 2),
      readNumber('stoneAmount', 'BILL_STONES', 2),
      { name: 'discountAmount', label: 'BILL_DISCOUNT', type: 'number', scale: 2, min: 0 },
      readNumber('lineTotal', 'BILL_LINE_TOTAL', 2),
    ],
  },
  // allowAdd false: only a scan adds a line (the screen, as 'system').
  editable: true, allowAdd: false, paging: false, showRowNumbers: true,
  columns: [
    { ...column('tagNo', 110), frozen: 'start' }, column('purityCode', 64), column('grossWt'), column('stoneWt'), column('netWt'),
    column('ratePerGram'), column('makingAmount'), column('stoneAmount'), column('discountAmount', 96, true), column('lineTotal'),
  ],
};

export const BILL_OLD_GOLD: GridDef = {
  entity: {
    name: 'BILL_OLD_GOLD',
    rowKey: 'lineNo',
    fields: [
      { name: 'lineNo', label: 'BILL_LINE', type: 'number', key: 'auto' },
      { name: 'description', label: 'BILL_GOLD_DESCRIPTION', type: 'text', required: true, maxLength: 200 },
      {
        name: 'metalType', label: 'BILL_METAL', type: 'select', required: true, defaults: { add: 'GOLD' },
        options: [{ code: 'GOLD', label: 'METAL_GOLD' }, { code: 'SILVER', label: 'METAL_SILVER' }],
      },
      { name: 'grossWt', label: 'BILL_GROSS_WT', type: 'number', scale: 3, min: 0, required: true },
      { name: 'lessWt', label: 'BILL_LESS_WT', type: 'number', scale: 3, min: 0 },
      { name: 'touchPercent', label: 'BILL_TOUCH', type: 'number', scale: 3, min: 0, max: 100, required: true },
      readNumber('netWt', 'BILL_NET_WT', 3),
      readNumber('fineWt', 'BILL_FINE_WT', 3),
      readNumber('ratePerGram', 'BILL_RATE', 2),
      readNumber('amount', 'BILL_AMOUNT', 2),
    ],
  },
  editable: true, paging: false,
  columns: [
    column('description', 200, true), column('metalType', 90, true), column('grossWt', undefined, true), column('lessWt', undefined, true),
    column('touchPercent', undefined, true), column('netWt'), column('fineWt'), column('ratePerGram'), column('amount'),
  ],
};

export const BILL_PAYMENTS: GridDef = {
  entity: {
    name: 'BILL_PAYMENTS',
    rowKey: 'lineNo',
    fields: [
      { name: 'lineNo', label: 'BILL_LINE', type: 'number', key: 'auto' },
      {
        name: 'mode', label: 'BILL_PAY_MODE', type: 'select', required: true, defaults: { add: 'CASH' },
        options: ['CASH', 'CARD', 'UPI', 'BANK', 'CHEQUE'].map((code) => ({ code, label: `PAY_MODE_${code}` })),
      },
      { name: 'amount', label: 'BILL_AMOUNT', type: 'number', scale: 2, min: 0, required: true },
      {
        name: 'reference', label: 'BILL_PAY_REFERENCE', type: 'text', maxLength: 60,
        // Traced by their reference, so the server can't store them without one (D18).
        rules: [{ when: { field: 'mode', in: ['UPI', 'BANK', 'CHEQUE'] }, then: { required: true } }],
      },
    ],
  },
  editable: true, paging: false,
  columns: [column('mode', 120, true), column('amount', 160, true), column('reference', undefined, true)],
};

/** Stays on the screen: the server gets only the amount the bill takes. */
export const BILL_CASH: EntityDef = {
  name: 'BILL_CASH',
  rowKey: 'cashReceived',
  fields: [{ name: 'cashReceived', label: 'BILL_CASH_RECEIVED', type: 'number', scale: 2, min: 0, prefix: 'UNIT_INR' }],
};
