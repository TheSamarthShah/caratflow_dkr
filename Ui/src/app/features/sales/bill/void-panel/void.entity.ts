import { EntityDef, GridDef } from '@cf/ui/core';
import { BILL_PAYMENTS } from '../bill.entity';

/**
 * Why the bill is voided. A one-line text, not a textarea: Enter moves on (it never confirms), like every field here.
 * The server keeps at most 500 characters.
 */
const REASON = { name: 'reason', label: 'VOID_REASON', type: 'text', required: true, maxLength: 500, hint: 'VOID_REASON_HINT' } as const;

export const VOID_FORM: EntityDef = { name: 'VOID_FORM', rowKey: 'reason', fields: [REASON] };

/** The same, for a bill that took old gold: the cashier confirms it went back to the customer. */
export const VOID_FORM_OLD_GOLD: EntityDef = {
  name: 'VOID_FORM', rowKey: 'reason',
  fields: [REASON, { name: 'oldGoldReturned', label: 'VOID_OLD_GOLD_RETURNED', type: 'checkbox' }],
};

/**
 * The money handed back: the payment grid's fields (mode, amount, the reference rule for UPI, bank and cheque), under its
 * own name. Rows start as the original payments with an EMPTY reference: the customer's UTR belongs to their payment, a
 * refund has its own, so the rule asks for it.
 */
export const VOID_REFUNDS: GridDef = {
  ...BILL_PAYMENTS,
  entity: { ...BILL_PAYMENTS.entity, name: 'VOID_REFUNDS' },
};
