import { EntityDef, FormLayout } from '@cf/ui/core';

/** The server checks everything again: the time's range, the Indian mobile number, the two numbers being the same. */
export const SUMMARY_SETTINGS: EntityDef = {
  name: 'summarySettings',
  rowKey: 'branchId',
  fields: [
    { name: 'sendAt', label: 'SUMMARY_SEND_AT', type: 'text', maxLength: 5, required: true, hint: 'SUMMARY_SEND_AT_HINT' },
    { name: 'discountLimit', label: 'SUMMARY_DISCOUNT_LIMIT', type: 'number', scale: 2, min: 0, required: true, prefix: 'UNIT_INR' },
    { name: 'sendOn', label: 'SUMMARY_SEND_ON', type: 'checkbox' },
    { name: 'phone', label: 'SUMMARY_PHONE', type: 'text', maxLength: 20, hint: 'SUMMARY_PHONE_HINT' },
    { name: 'phoneAgain', label: 'SUMMARY_PHONE_AGAIN', type: 'text', maxLength: 20, hint: 'SUMMARY_PHONE_AGAIN_HINT' },
  ],
};
export const SUMMARY_SETTINGS_LAYOUT: FormLayout = {
  sections: [{ columns: 1, fields: ['sendAt', 'discountLimit', 'sendOn', 'phone', 'phoneAgain'] }],
};
