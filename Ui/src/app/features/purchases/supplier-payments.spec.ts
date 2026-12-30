import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal, Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { CfConfirm } from '@cf/ui/templates';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../cf-ui.providers';
import { Permission } from '../../core/auth/permissions';
import { SessionService } from '../../core/auth/session.service';
import { MessageService } from '../../core/services/message.service';
import { SupplierAccountPage } from './account/account';
import { SupplierDue } from './due/due';
import { SupplierPay } from './pay/pay';
import { SupplierPaymentView } from './payment/payment';
import { SupplierPayments } from './payments/payments';
import { PurchaseApi, SupplierAccount, SupplierAccountLine, SupplierPayment, SupplierPaymentRequest } from './purchase-api';
import { SupplierListsState } from './supplier-lists.state';

type Row = Record<string, unknown>;
const LINE: SupplierAccountLine = {
  id: 31, day: '2026-12-01', kind: 'BILL', docNo: 'MAIN/P2627/000004', billId: 4, paymentId: null, returnId: null, moneyBackId: null, branchName: 'Main', supplierBillNo: 'A-12', payBy: '2026-12-20', mode: null,
  reference: null, chequeDate: null, stoodOn: null, note: null, takesBack: false, takenBack: false, amount: 60000, balance: 60000,
};
/** Owes 90,000: bill 4 of 60,000 (due first) and bill 5 of 30,000. */
const ACCOUNT: SupplierAccount = {
  supplierId: 9, name: 'Shree Gold', partyCode: 'S001', phone: null, isActive: true, today: '2026-12-28', balance: 90000, customerBalance: 0, cashToday: 0, cashLimit: 10000,
  hasOpening: false, lines: [LINE],
  open: [
    { entryId: 31, kind: 'BILL', docNo: 'MAIN/P2627/000004', billId: 4, supplierBillNo: 'A-12', branchName: 'Main', payBy: '2026-12-20', amount: 60000, due: 60000 },
    { entryId: 32, kind: 'BILL', docNo: 'MAIN/P2627/000005', billId: 5, supplierBillNo: 'A-19', branchName: 'Main', payBy: '2027-01-05', amount: 30000, due: 30000 },
  ],
};
const PAYMENT: SupplierPayment = {
  id: 7, paymentNo: 'MAIN/V2627/000001', day: '2026-12-28', supplierId: 9, supplierName: 'Shree Gold', supplierGstin: '24X', supplierPhone: null, mode: 'CASH', amount: 12000,
  reference: null, chequeDate: null, note: null, cashDayTotal: 12000, correctsId: null, correctsNo: null, correctedById: null, correctedByNo: null, balanceAfter: 78000,
  parts: [{ entryId: 31, kind: 'BILL', docNo: 'MAIN/P2627/000004', supplierBillNo: 'A-12', amount: 12000 }],
  seller: { name: 'Shree Jewellers', legalName: null, address: '1 MG Road', phone: null, gstin: null }, createdAt: '2026-12-28T06:30:00Z', createdBy: 'Ravi', copies: 0,
};
const LOST = { success: false, data: null, traceId: 't', timestamp: '', status: 0, messages: [] };
const refusal = (status: number, ...codes: [string, string?][]) =>
  ({ ...LOST, status, messages: codes.map(([code, field]) => ({ code, field, text: code, displayType: 'DIALOG', severity: 'ERROR' })) });

const api = {
  account: vi.fn(), pay: vi.fn(), takeBack: vi.fn(), print: vi.fn(), payment: vi.fn(), payments: vi.fn(), due: vi.fn(), saveOpening: vi.fn(), takeOpeningBack: vi.fn(),
};
const confirm = { ask: vi.fn(), discardChanges: vi.fn() };
let denied: string[];
let navigate: ReturnType<typeof vi.spyOn>;

beforeEach(() => {
  denied = [];
  for (const f of [...Object.values(api), ...Object.values(confirm)]) f.mockReset();
  api.account.mockResolvedValue(ACCOUNT);
  api.pay.mockResolvedValue({ payment: PAYMENT, alreadySaved: false, different: false });
  api.payment.mockResolvedValue(PAYMENT);
  api.payments.mockResolvedValue({ today: '2026-12-28', from: '2026-11-29', to: '2026-12-28', rows: [], sums: [] });
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]), { provide: PurchaseApi, useValue: api }, { provide: CfConfirm, useValue: confirm },
      { provide: SessionService, useValue: { can: (p: string) => !denied.includes(p), session: signal({ branchName: 'Main' }), accessToken: signal(null) } },
    ],
  });
  navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const messages = TestBed.inject(MessageService);
  const show = (code: string, params?: Row) => (params ? `${code}(${Object.values(params).join('|')})` : code);
  const resolve = messages.resolve.bind(messages);
  vi.spyOn(messages, 'resolve').mockImplementation((code, params, field) => ({ ...resolve(code, params, field), text: show(code, params) }));
  vi.spyOn(messages, 'resolveEnglish').mockImplementation(show);
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
/** Without the banner's icon, whose name is its text. */
const plain = (e: Element | null) => e?.textContent?.replace(/\s+/g, ' ').trim().replace(/^(info|warning|error) ?/, '');
async function open<T>(type: Type<T>, inputs: Row = {}) {
  const fixture = TestBed.createComponent(type);
  for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
  await settle(fixture);
  const registry = TestBed.inject(ScreenActionRegistry);
  const root = fixture.nativeElement as HTMLElement;
  return {
    page: fixture.componentInstance, root, settle: () => settle(fixture),
    run: async (id: string) => { await registry.run(id); await settle(fixture); },
    enabled: (id: string) => !!registry.actions().find((a) => a.id === id)?.enabled(),
    text: (field: string) => plain(root.querySelector(`[data-cf-field="${field}"]`)),
    texts: (field: string) => [...root.querySelectorAll(`[data-cf-field="${field}"]`)].map((e) => plain(e)!),
  };
}
interface Grid { rows(): Row[]; keyOf(r: object): number; setCell(k: number, f: string, v: unknown): void }
async function openPay(inputs: Row = { supplier: '9' }) {
  const s = await open(SupplierPay, inputs);
  const inner = s.page as unknown as { form: () => { set(p: Row): void }; grid: () => Grid };
  return {
    ...s,
    set: async (patch: Row) => { inner.form().set(patch); await s.settle(); },
    tick: async (...keys: number[]) => { s.page.ticked.set(keys); await s.settle(); },
    pays: () => inner.grid().rows().map((r) => r['pay'] ?? null),
    payPart: async (at: number, value: number) => { inner.grid().setCell(inner.grid().keyOf(inner.grid().rows()[at]), 'pay', value); await s.settle(); },
  };
}
const sent = (call = 0) => api.pay.mock.calls[call][0] as SupplierPaymentRequest;

describe('SupplierPay (D27)', () => {
  it('from a bill: that bill is ticked, its rest is the amount; one more tick adds up, untick takes off', async () => {
    const s = await openPay({ supplier: '9', bill: '5' });
    expect([s.page.value()['amount'], s.pays()]).toEqual([30000, [null, 30000]]);
    expect(s.page.hasUnsavedChanges()).toBe(false);
    await s.tick(32, 31);
    expect([s.page.value()['amount'], s.pays()]).toEqual([90000, [60000, 30000]]);
    await s.tick();
    expect(s.page.value()['amount']).toBeNull();
  });

  it('a typed amount stays when a bill is ticked, and goes to that bill', async () => {
    const s = await openPay();
    await s.set({ amount: 20000 });
    expect(s.pays()).toEqual([20000, null]); // what is due first
    await s.tick(32);
    expect([s.page.value()['amount'], s.pays()]).toEqual([20000, [null, 20000]]);
  });

  it('F9 asks and F9 saves: the parts shown are the parts sent, with what was due', async () => {
    const s = await openPay({ supplier: '9', debt: '31' });
    await s.set({ amount: 70000, mode: 'CHEQUE', reference: '000123' });
    await s.set({ chequeDate: '2027-01-10' }); // its box is there only for a cheque
    await s.run('savePayment');
    expect(api.pay).not.toHaveBeenCalled();
    expect(s.text('payment.ask')).toBe('SUPPLIER_PAY_ASK(70,000.00|PAY_MODE_CHEQUE|Shree Gold)');
    expect(s.texts('payment.askLine')).toEqual([
      'SUPPLIER_CHEQUE_DATED(10/01/2027)', 'MAIN/P2627/000004 · A-12: ₹60,000.00', 'SUPPLIER_ON_ACCOUNT(10,000.00)', 'SUPPLIER_AFTER(SUPPLIER_WE_OWE(20,000.00))']);
    await s.run('confirmPayment');
    expect(sent()).toMatchObject({
      supplierId: 9, mode: 'CHEQUE', amount: '70000.00', reference: '000123', chequeDate: '2027-01-10', advance: null, cashDayTotal: null,
      bills: [{ entryId: 31, amount: '60000.00', due: '60000.00' }],
    });
    expect(navigate).toHaveBeenCalledWith(['/purchases/payments', 7], expect.objectContaining({ replaceUrl: true }));
  });

  it('a cheque date typed before the mode was changed is not sent', async () => {
    const s = await openPay();
    await s.set({ amount: 100, mode: 'CHEQUE' });
    await s.set({ chequeDate: '2027-01-10' });
    await s.set({ mode: 'UPI', reference: 'u1' });
    await s.run('savePayment');
    await s.run('confirmPayment');
    expect(sent().chequeDate).toBeNull();
  });

  it('more than is owed is asked once more; if the balance moved meanwhile, asked again with the new sum', async () => {
    const s = await openPay();
    await s.set({ amount: 100000, reference: 'u1' });
    await s.run('savePayment');
    expect(s.texts('payment.askWarning')).toEqual(['SUPPLIER_ADVANCE_ASK(10,000.00)']);
    api.pay.mockRejectedValueOnce(refusal(422, ['SUPPLIER_MORE_THAN_OWED', 'advance']));
    api.account.mockResolvedValue({ ...ACCOUNT, balance: 60000, open: [ACCOUNT.open[0]] });
    await s.run('confirmPayment');
    expect(sent().advance).toBe('10000.00');
    expect(s.text('payment.error')).toContain('SUPPLIER_MORE_THAN_OWED');
    expect(navigate).not.toHaveBeenCalled();
    await s.run('savePayment');
    expect(s.texts('payment.askWarning')).toEqual(['SUPPLIER_ADVANCE_ASK(40,000.00)']);
    await s.run('confirmPayment');
    expect([sent(1).advance, sent(1).saveKey]).toEqual(['40000.00', sent(0).saveKey]);
  });

  it('more cash in a day than the limit: a warning on the screen and in the question, then it is saved', async () => {
    api.account.mockResolvedValue({ ...ACCOUNT, cashToday: 6000 });
    const s = await openPay();
    await s.set({ amount: 4000, mode: 'CASH' });
    expect(s.text('payment.cash')).toBeUndefined(); // 10,000.00 is not more than 10,000.00
    await s.set({ amount: 4000.01 });
    expect(s.text('payment.cash')).toContain('SUPPLIER_CASH_ASK(10,000.01|10,000.00)');
    await s.run('savePayment');
    expect(s.texts('payment.askWarning')).toEqual(['SUPPLIER_CASH_ASK(10,000.01|10,000.00)']);
    await s.run('confirmPayment');
    expect(sent().cashDayTotal).toBe('10000.01');
    await s.set({ mode: 'UPI', reference: 'u1' });
    expect(s.text('payment.cash')).toBeUndefined();
  });

  it('a held F9 asks and never saves; after letting go, the next press does', async () => {
    const s = await openPay();
    await s.set({ amount: 100, mode: 'CASH' });
    const key = async (type: 'keydown' | 'keyup') => {
      document.body.dispatchEvent(new KeyboardEvent(type, { key: 'F9', code: 'F9', bubbles: true, cancelable: true }));
      await s.settle();
    };
    await key('keydown');
    expect(s.page.prompt()).not.toBeNull();
    for (let i = 0; i < 4; i++) await key('keydown'); // repeats of the held key
    expect(api.pay).not.toHaveBeenCalled();
    await key('keyup');
    await key('keydown');
    expect(api.pay).toHaveBeenCalledOnce();
  });

  it('a lost answer locks the screen; Alt+R sends the same payment with the same key; leaving asks', async () => {
    api.pay.mockRejectedValueOnce(LOST);
    const s = await openPay();
    await s.set({ amount: 100, mode: 'CASH' });
    await s.run('savePayment');
    await s.run('confirmPayment');
    expect(s.text('payment.unknown')).toBeDefined();
    expect(s.root.querySelector('.ppay-parts')!.hasAttribute('inert')).toBe(true);
    confirm.ask.mockResolvedValue(false);
    expect(await s.page.mayLeave()).toBe(false);
    expect(confirm.ask).toHaveBeenCalledWith(expect.objectContaining({ message: 'SUPPLIER_PAY_LEAVE_UNKNOWN' }));
    await s.run('retry');
    expect(sent(1)).toEqual(sent(0));
    expect(navigate).toHaveBeenCalledOnce();
  });

  it('refused for another reason: parts typed by hand stay as long as nothing moved', async () => {
    const s = await openPay();
    await s.set({ amount: 40000, mode: 'CHEQUE', reference: '1' });
    await s.set({ chequeDate: '2029-01-01' });
    await s.payPart(0, 10000);
    await s.payPart(1, 30000);
    await s.run('savePayment');
    api.pay.mockRejectedValueOnce(refusal(422, ['SUPPLIER_CHEQUE_DATE', 'chequeDate']));
    await s.run('confirmPayment');
    expect(s.pays()).toEqual([10000, 30000]);
    expect(s.page.formMessages()).toMatchObject([{ field: 'chequeDate' }]);
  });

  it('a bill that is paid already says so; a supplier who is not active cannot be paid', async () => {
    const paid = await openPay({ supplier: '9', bill: '77' });
    expect(paid.text('payment.notice')).toBe('SUPPLIER_ALREADY_PAID');
    api.account.mockResolvedValue({ ...ACCOUNT, isActive: false });
    const s = await openPay();
    expect(s.text('payment.inactive')).toBe('SUPPLIER_INACTIVE_NOTE');
    expect(s.enabled('savePayment')).toBe(false);
  });
});

describe('SupplierPaymentView and its voucher (D27)', () => {
  it.each([['CASH', '12,000.00'], ['BANK', '12,000.00']])('the supplier signs for amount and mode: %s', async (mode, amount) => {
    api.payment.mockResolvedValue({ ...PAYMENT, mode });
    const s = await open(SupplierPaymentView, { id: '7' });
    expect(s.text('payment.sign')).toContain(`PRINT_VOUCHER_RECEIVED_${mode}(${amount})`);
  });

  it('taken back: NOT VALID, nobody signs for the money, and it cannot be taken back again', async () => {
    api.payment.mockResolvedValue({ ...PAYMENT, correctedById: 8, correctedByNo: 'MAIN/V2627/000002' });
    const s = await open(SupplierPaymentView, { id: '7' });
    expect(s.text('payment.correctedBy')).toContain('RECEIPT_CORRECTED_BY');
    expect(s.text('payment.sign')).toBe('PRINT_SUPPLIER_SIGNATURE');
    expect(s.enabled('takeBack')).toBe(false);
  });

  it('the first print is the original, a later one a reprint with its number', async () => {
    const papers: string[] = [];
    vi.spyOn(window, 'print').mockImplementation(() => {
      papers.push(document.querySelector('.cf-print-host')!.textContent!);
      window.dispatchEvent(new Event('afterprint'));
    });
    const copy = (copyNo: number) => ({ copyNo, printedAt: '2026-12-28T09:00:00Z', printedBy: 'Meena', payment: { ...PAYMENT, copies: copyNo } });
    api.print.mockResolvedValueOnce(copy(1)).mockResolvedValueOnce(copy(2));
    const s = await open(SupplierPaymentView, { id: '7' });
    await s.run('print');
    await s.run('print');
    expect(papers.map((p) => [p.includes('PRINT_RECEIPT_ORIGINAL'), p.includes('PRINT_REPRINT(2)')])).toEqual([[true, false], [false, true]]);
  });

  it('taking back needs a reason; a lost answer sends the same one again', async () => {
    const s = await open(SupplierPaymentView, { id: '7' });
    await s.run('takeBack');
    await s.run('sendBack');
    expect(api.takeBack).not.toHaveBeenCalled();
    s.page.note.set({ note: ' cheque bounced ' });
    await s.settle();
    api.takeBack.mockRejectedValueOnce(LOST).mockResolvedValueOnce({ payment: { ...PAYMENT, id: 8 }, alreadySaved: true, different: false });
    await s.run('sendBack');
    expect(s.text('payment.unknown')).toBeDefined();
    await s.run('sendBack');
    expect(api.takeBack.mock.calls[0][1].note).toBe('cheque bounced');
    expect(api.takeBack.mock.calls[1]).toEqual(api.takeBack.mock.calls[0]);
    expect(navigate).toHaveBeenCalledWith(['/purchases/payments', 8], expect.anything());
  });

  it('the auditor looks: no print, no taking back', async () => {
    denied = [Permission.purchasePay];
    const s = await open(SupplierPaymentView, { id: '7' });
    expect(['print', 'takeBack', 'nextPayment', 'account'].map(s.enabled)).toEqual([false, false, false, true]);
  });
});

describe('returns and money back on the supplier pages (D27 step 3)', () => {
  it('the account names returns and money back, opens them, and offers money back only while the supplier holds money', async () => {
    const back = { ...LINE, billId: null, supplierBillNo: null, payBy: null };
    api.account.mockResolvedValue({ ...ACCOUNT, balance: -500, open: [], lines: [
      { ...back, id: 1, kind: 'RETURN', docNo: 'G1', returnId: 70, amount: -1500, balance: -1500 },
      { ...back, id: 2, kind: 'MONEY_BACK', docNo: 'W1', moneyBackId: 3, mode: 'CASH', amount: 1000, balance: -500 },
    ] });
    const s = await open(SupplierAccountPage, { id: '9' });
    expect(s.page.rows().map((r) => r['doc'])).toEqual(['SUPPLIER_KIND_RETURN(G1)', 'SUPPLIER_KIND_MONEY_BACK_MODE(W1|PAY_MODE_CASH)']);
    s.page.rows().forEach((r) => s.page.open(r));
    await s.run('moneyBack');
    await s.run('goodsBack');
    expect(navigate.mock.calls.map((c: unknown[]) => c[0])).toEqual([['/purchases/returns', 70], ['/purchases/money-back', 3], ['/purchases/money-back'], ['/purchases/return']]);
    api.account.mockResolvedValue({ ...ACCOUNT, supplierId: 10 });
    expect((await open(SupplierAccountPage, { id: '10' })).enabled('moneyBack')).toBe(false);
  });

  it('a debt left by money back has a name on the pay screen, and is paid like any other', async () => {
    api.account.mockResolvedValue({ ...ACCOUNT, balance: 700, open: [{ ...ACCOUNT.open[0], entryId: 50, kind: 'MONEY_BACK', docNo: 'W1', billId: null, supplierBillNo: null, payBy: null, amount: 700, due: 700 }] });
    const s = await openPay({ supplier: '9', debt: '50' });
    await s.set({ reference: 'u1' });
    await s.run('savePayment');
    expect(s.texts('payment.askLine')[0]).toBe('SUPPLIER_KIND_MONEY_BACK(W1): ₹700.00');
    await s.run('confirmPayment');
    expect(sent().bills).toEqual([{ entryId: 50, amount: '700.00', due: '700.00' }]);
  });

  it('the payments list shows money back apart from the sums', async () => {
    api.payments.mockResolvedValue({
      today: '2026-12-28', from: '2026-11-29', to: '2026-12-28', rows: [], sums: [],
      moneyBack: [{ id: 3, day: '2026-12-28', moneyBackNo: 'W1', supplierId: 9, supplierName: 'Shree Gold', mode: 'CASH', reference: null, chequeDate: null, amount: 500, createdBy: 'Ravi', correctsNo: null, correctedByNo: null }],
    });
    const s = await open(SupplierPayments);
    expect(s.root.querySelector('[data-cf-part="moneyBack"]')?.textContent).toContain('500.00');
    expect(s.text('payments.sums')).not.toContain('500');
    s.page.openMoneyBack(s.page.moneyBack()[0]);
    expect(navigate).toHaveBeenCalledWith(['/purchases/money-back', 3]);
  });
});

describe('SupplierPayments and SupplierDue (D27)', () => {
  it('payments: sums per mode, what was taken back is marked, Enter opens the payment', async () => {
    const row = { id: 7, day: '2026-12-28', paymentNo: 'V1', supplierId: 9, supplierName: 'Shree Gold', mode: 'CASH', reference: null, chequeDate: null, amount: 12000, createdBy: 'Ravi', correctsNo: null, correctedByNo: 'V2' };
    api.payments.mockResolvedValue({
      today: '2026-12-28', from: '2026-11-29', to: '2026-12-28', rows: [row, { ...row, id: 8, paymentNo: 'V2', amount: -12000, correctsNo: 'V1', correctedByNo: null }],
      sums: [{ mode: 'CASH', payments: 1, paid: 12000, takenBack: 12000 }, { mode: 'UPI', payments: 2, paid: 500, takenBack: 0 }],
    });
    const s = await open(SupplierPayments);
    expect(api.payments).toHaveBeenCalledWith({ show: 'DAYS', from: null, to: null, mode: null, supplierId: null });
    expect(s.text('payments.sums')).toContain('SUPPLIER_MODE_SUM_BACK(PAY_MODE_CASH|1|12,000.00|12,000.00)');
    expect(s.text('payments.sums')).toContain('SUPPLIER_MODE_SUM(PAY_MODE_UPI|2|500.00|0.00)');
    expect(s.page.rows().map((r) => r['marks'])).toEqual(['SUPPLIER_TAKEN_BACK_BY(V2)', 'SUPPLIER_TAKES_BACK(V1)']);
    s.page.open(row);
    expect(navigate).toHaveBeenCalledWith(['/purchases/payments', 7]);
  });

  it("the summary's cheque line opens the cheques, without the days of the hidden boxes", async () => {
    vi.spyOn(TestBed.inject(SupplierListsState), 'restore').mockReturnValue({ filters: { show: 'CHEQUES', from: '2026-12-01', mode: 'CASH' }, query: null, openedId: null });
    await open(SupplierPayments);
    expect(api.payments).toHaveBeenCalledWith({ show: 'CHEQUES', from: null, to: null, mode: null, supplierId: null });
  });

  const due = {
    today: '2026-12-28', total: 90000, count: 1, suppliers: [], advances: [],
    sums: [{ when: 'OVERDUE', debts: 1, amount: 60000 }, { when: 'SOON', debts: 1, amount: 30000 }, { when: 'LATER', debts: 0, amount: 0 }, { when: 'NONE', debts: 0, amount: 0 }],
    bills: [{ ...ACCOUNT.open[0], supplierId: 9, supplierName: 'Shree Gold', isActive: true, when: 'OVERDUE', days: -8 }],
  };
  it('due: Enter pays that bill; the account opens for the auditor and for a supplier who is not active', async () => {
    api.due.mockResolvedValue(due);
    const s = await open(SupplierDue);
    expect(api.due).toHaveBeenCalledWith({ show: 'BILL', when: null, text: null, allBranches: false, page: { index: 0, size: 50 } });
    expect(s.text('due.OVERDUE')).toBe('SUPPLIER_DUE_SUM(SUPPLIER_DUE_OVERDUE|1|60,000.00)');
    expect(s.page.rows()[0]['whenText']).toBe('SUPPLIER_DUE_SINCE(8)');
    s.page.open(s.page.rows()[0]);
    expect(navigate).toHaveBeenLastCalledWith(['/purchases/pay'], { queryParams: { supplier: 9, debt: 31 } });
    s.page.open({ ...s.page.rows()[0], isActive: false });
    expect(navigate).toHaveBeenLastCalledWith(['/purchases/accounts', 9]);
  });

  it('suppliers holding an advance: their own list, asked for without a day', async () => {
    vi.spyOn(TestBed.inject(SupplierListsState), 'restore').mockReturnValue({ filters: { show: 'ADVANCE', when: 'SOON', allBranches: true }, query: null, openedId: null });
    api.due.mockResolvedValue({ ...due, sums: [], bills: [], total: 5000, advances: [{ supplierId: 9, partyCode: 'S001', supplierName: 'Shree Gold', phone: null, isActive: true, advance: 5000, lastPaid: '2026-12-01' }] });
    const s = await open(SupplierDue);
    expect(api.due).toHaveBeenCalledWith(expect.objectContaining({ show: 'ADVANCE', when: null, allBranches: false }));
    expect(s.text('due.total')).toBe('SUPPLIER_ADVANCE_TOTAL(5,000.00)');
    s.page.open(s.page.rows()[0]);
    expect(navigate).toHaveBeenLastCalledWith(['/purchases/accounts', 9]);
  });
});

describe('SupplierAccountPage: payments and the opening balance (D27)', () => {
  it('shows a payment with its cheque, what is still due on a bill, and both balances', async () => {
    api.account.mockResolvedValue({
      ...ACCOUNT, balance: -5000, customerBalance: 700,
      lines: [LINE, { ...LINE, id: 40, kind: 'PAYMENT', docNo: 'V1', billId: null, paymentId: 7, supplierBillNo: null, payBy: null, mode: 'CHEQUE', reference: '000123', chequeDate: '2027-01-10', amount: -65000, balance: -5000 }],
    });
    const s = await open(SupplierAccountPage, { id: '9' });
    expect(s.text('supplier.balance')).toBe('SUPPLIER_PAID_AHEAD(5,000.00)');
    expect(s.text('supplier.customer')).toBe('SUPPLIER_OWES_US(700.00)');
    const [bill, payment] = s.page.rows();
    expect([bill['due'], payment['due']]).toEqual([60000, null]);
    expect([payment['doc'], payment['marks']]).toEqual(['SUPPLIER_KIND_PAYMENT(V1|PAY_MODE_CHEQUE)', '000123 · SUPPLIER_CHEQUE_DATED(10/01/2027)']);
    s.page.open(payment);
    expect(navigate).toHaveBeenLastCalledWith(['/purchases/payments', 7]);
    await s.run('pay');
    expect(navigate).toHaveBeenLastCalledWith(['/purchases/pay'], { queryParams: { supplier: 9 } });
  });

  it('an opening balance warns about bills entered twice; a lost answer sends the same one again', async () => {
    const s = await open(SupplierAccountPage, { id: '9' });
    await s.run('opening');
    expect(s.text('supplier.openingWarning')).toBe('SUPPLIER_OPENING_WARNING');
    s.page.openingValue.set({ side: 'OWE', amount: 25000, stoodOn: '2026-03-31', payBy: '2026-12-31' });
    await s.settle();
    api.saveOpening.mockRejectedValueOnce(LOST).mockResolvedValueOnce({ ...ACCOUNT, hasOpening: true });
    await s.run('saveOpening');
    expect(s.text('supplier.openingUnknown')).toBeDefined();
    expect(s.enabled('cancelOpening')).toBe(false);
    await s.run('saveOpening');
    expect(api.saveOpening.mock.calls[0]).toEqual([9, expect.objectContaining({ weOwe: true, amount: '25000.00', stoodOn: '2026-03-31', payBy: '2026-12-31' })]);
    expect(api.saveOpening.mock.calls[1]).toEqual(api.saveOpening.mock.calls[0]);
    await s.run('opening');
    expect(s.page.opening()).toBe('takeBack');
  });

  it('a manager pays but enters no opening balance; an inactive supplier gets neither', async () => {
    denied = [Permission.purchaseOpening];
    const s = await open(SupplierAccountPage, { id: '9' });
    expect(['pay', 'opening'].map(s.enabled)).toEqual([true, false]);
    denied = [];
    api.account.mockResolvedValue({ ...ACCOUNT, isActive: false });
    const inactive = await open(SupplierAccountPage, { id: '10' });
    expect(['pay', 'opening'].map(inactive.enabled)).toEqual([false, false]);
    expect(inactive.text('supplier.inactive')).toBeDefined();
  });
});
