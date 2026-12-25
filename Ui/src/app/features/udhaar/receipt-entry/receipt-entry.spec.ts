import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { Decimal } from '@cf/ui/core';
import { CfConfirm } from '@cf/ui/templates';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { SessionService } from '../../../core/auth/session.service';
import { MessageService } from '../../../core/services/message.service';
import { Account, ReceiptAnswer, ReceiptRequest, UdhaarApi } from '../udhaar-api';
import { divideOldestFirst } from '../udhaar-text';
import { ReceiptEntry } from './receipt-entry';

/** Owes 90,000: bill A 60,000 (older) and bill B 30,000. */
const ACCOUNT: Account = {
  partyId: 5, partyCode: 'P001', name: 'Meena Shah', phone: '9876543210', address: null, creditLimit: 100000, balance: 90000, today: '2026-12-25',
  lines: [], samePhone: [],
  open: [
    { id: 11, kind: 'BILL', docNo: 'MAIN/2627/000001', branchName: 'Main', since: '2026-11-01', days: 54, amount: 60000, due: 60000 },
    { id: 12, kind: 'BILL', docNo: 'MAIN/2627/000009', branchName: 'Main', since: '2026-12-01', days: 24, amount: 30000, due: 30000 },
  ],
};
const ANSWER = { receipt: { id: 77, receiptNo: 'MAIN/R/2627/000001' }, alreadySaved: false, different: false } as unknown as ReceiptAnswer;
const LOST = { success: false, data: null, traceId: 't', timestamp: '', status: 0, messages: [] };
const refusal = (status: number, code: string, field?: string) =>
  ({ ...LOST, status, messages: [{ code, field, text: code, displayType: 'DIALOG', severity: 'ERROR' }] });

const api = { account: vi.fn(), receive: vi.fn(), payBack: vi.fn() };
const confirm = { ask: vi.fn(), discardChanges: vi.fn() };
let navigate: ReturnType<typeof vi.spyOn>;

beforeEach(() => {
  api.account.mockReset().mockResolvedValue(ACCOUNT);
  api.receive.mockReset().mockResolvedValue(ANSWER);
  api.payBack.mockReset().mockResolvedValue(ANSWER);
  confirm.ask.mockReset();
  confirm.discardChanges.mockReset();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]), { provide: UdhaarApi, useValue: api },
      { provide: CfConfirm, useValue: confirm }, { provide: SessionService, useValue: { can: () => true, accessToken: signal(null) } },
    ],
  });
  navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const messages = TestBed.inject(MessageService);
  const resolve = messages.resolve.bind(messages);
  vi.spyOn(messages, 'resolve').mockImplementation((code, params, field) =>
    ({ ...resolve(code, params, field), text: params ? `${code}(${Object.values(params).join('|')})` : code }));
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
async function open(payBack = false) {
  const fixture = TestBed.createComponent(ReceiptEntry);
  fixture.componentRef.setInput('party', '5');
  if (payBack) fixture.componentRef.setInput('payBack', true);
  await settle(fixture);
  const screen = fixture.componentInstance;
  const root = fixture.nativeElement as HTMLElement;
  const run = async (id: string) => {
    await TestBed.inject(ScreenActionRegistry).run(id);
    await settle(fixture);
  };
  const set = async (patch: Record<string, unknown>) => {
    (screen as unknown as { form: () => { set(p: object): void } }).form().set(patch);
    await settle(fixture);
  };
  interface Grid { rows(): Record<string, unknown>[]; keyOf(r: object): number; setCell(k: number, f: string, v: unknown): void }
  const grid = () => (screen as unknown as { grid: () => Grid }).grid();
  const pays = () => grid().rows().map((r) => r['pay'] ?? null);
  const pay = async (at: number, value: number | null) => {
    grid().setCell(grid().keyOf(grid().rows()[at]), 'pay', value);
    await settle(fixture);
  };
  const text = (name: string) => root.querySelector(`[data-cf-field="receipt.${name}"]`)?.textContent?.trim();
  return { fixture, screen, root, run, set, pays, pay, text, settle: () => settle(fixture) };
}
const sentBody = (call = 0) => api.receive.mock.calls[call][0] as ReceiptRequest;

describe('dividing money over debts', () => {
  it('oldest first, to the paisa, never more than is due', () => {
    const divide = (amount: string, ...dues: number[]) => divideOldestFirst(Decimal.from(amount)!, dues).map((d) => d.toString(2));
    expect(divide('70000', 60000, 30000)).toEqual(['60000.00', '10000.00']);
    expect(divide('0.30', 0.1, 0.2, 5)).toEqual(['0.10', '0.20', '0.00']);
    expect(divide('100000', 60000, 30000)).toEqual(['60000.00', '30000.00']);
    expect(divide('-5', 60000)).toEqual(['0.00']);
  });
});

describe('ReceiptEntry (D24)', () => {
  it('opened from an account: customer filled in, cursor at the amount, the money on the oldest bill first', async () => {
    const { set, pays, text } = await open();
    expect(document.activeElement?.closest('[data-cf-field]')?.getAttribute('data-cf-field')).toBe('amount');
    expect(text('now')).toBe('ACCOUNT_OWES(90,000.00)');
    await set({ amount: 70000 });
    expect(pays()).toEqual([60000, 10000]);
    expect(text('after')).toContain('ACCOUNT_OWES(20,000.00)');
    await set({ amount: 25000 });
    expect(pays()).toEqual([25000, null]);
  });

  it('F9 asks, F9 saves: the parts shown are the parts sent, with what was due, and the stored receipt opens', async () => {
    const { run, set, screen } = await open();
    await set({ amount: 70000 });
    await run('saveReceipt');
    expect(api.receive).not.toHaveBeenCalled();
    expect(screen.prompt()!.credit).toBeNull();
    await run('confirmReceipt');
    expect(sentBody()).toMatchObject({
      partyId: 5, mode: 'CASH', amount: '70000.00', keepAsCredit: false,
      bills: [{ entryId: 11, amount: '60000.00', due: '60000.00' }, { entryId: 12, amount: '10000.00', due: '30000.00' }],
    });
    expect(navigate).toHaveBeenCalledWith(['/udhaar/receipts', 77], expect.objectContaining({ replaceUrl: true }));
  });

  it('a part changed by hand stays when the amount changes; Alt+O divides again', async () => {
    const { set, pay, pays, run, text } = await open();
    await set({ amount: 40000 });
    await pay(0, 10000);
    await pay(1, 30000);
    await set({ amount: 50000 });
    expect(pays()).toEqual([10000, 30000]);
    expect(text('onAccount')).toContain('10,000.00');
    await run('oldestFirst');
    expect(pays()).toEqual([50000, null]);
  });

  it('parts above the amount, or above what is due, stop before anything is sent', async () => {
    const { set, pay, run, screen, text } = await open();
    await set({ amount: 20000 });
    await pay(1, 5000);
    await run('saveReceipt');
    expect(text('error')).toContain('RECEIPT_PARTS_TOO_MUCH(25,000.00|20,000.00)');
    await set({ amount: 95000 });
    await pay(1, 30000.01);
    await run('saveReceipt');
    expect(text('error')).toContain('RECEIPT_PART_OVER_DUE');
    expect(screen.prompt()).toBeNull();
    expect(api.receive).not.toHaveBeenCalled();
  });

  it('more than is owed: the confirm panel says it stays as credit, and only then is it sent as such', async () => {
    const { set, run, screen, text } = await open();
    await set({ amount: 100000 });
    expect(text('credit')).toContain('RECEIPT_CREDIT(10,000.00)');
    await run('saveReceipt');
    expect(screen.prompt()!.credit).toContain('10,000.00');
    await run('confirmReceipt');
    expect(sentBody().keepAsCredit).toBe(true);
  });

  it('a lost answer locks the screen; Alt+R sends the same receipt with the same key', async () => {
    api.receive.mockRejectedValueOnce(LOST);
    const { set, run, screen, text, root } = await open();
    await set({ amount: 70000 });
    await run('saveReceipt');
    await run('confirmReceipt');
    expect(text('unknown')).toBeDefined();
    expect(root.querySelector('.uentry-parts')!.hasAttribute('inert')).toBe(true);
    expect(navigate).not.toHaveBeenCalled();
    confirm.ask.mockResolvedValue(false);
    expect(await screen.mayLeave()).toBe(false);
    expect(confirm.ask).toHaveBeenCalledWith(expect.objectContaining({ message: 'RECEIPT_LEAVE_UNKNOWN' }));
    await run('retry');
    expect(sentBody(1)).toEqual(sentBody(0));
    expect(navigate).toHaveBeenCalledOnce();
  });

  it('leaving with a missing answer asks about this receipt, not about a bill', async () => {
    const { set, run, screen } = await open();
    await set({ amount: 100 });
    await run('saveReceipt');
    api.receive.mockRejectedValueOnce(LOST);
    await run('confirmReceipt');
    await screen.mayLeave();
    expect(confirm.ask).toHaveBeenCalledWith(expect.objectContaining({ title: 'RECEIPT_LEAVE_TITLE', message: 'RECEIPT_LEAVE_UNKNOWN' }));
  });

  it('F9 is "Save receipt" or "Pay back", on the button and in the status bar', async () => {
    const labels = async (payBack: boolean) => {
      const { fixture, root, screen } = await open(payBack);
      const both = [root.querySelector('[data-cf-action="saveReceipt"]')?.textContent?.trim(), screen.statusKeys().find((k) => k.key === 'F9')?.label];
      fixture.destroy();
      return both;
    };
    expect(await labels(false)).toEqual(['RECEIPT_SAVEF9', 'RECEIPT_SAVE']);
    expect(await labels(true)).toEqual(['PAY_BACK_SAVEF9', 'PAY_BACK_SAVE']);
  });

  it('signed out while an answer is missing: still not known, so still locked', async () => {
    api.receive.mockRejectedValueOnce(LOST).mockRejectedValueOnce(refusal(401, 'UNAUTHORIZED'));
    const { set, run, screen } = await open();
    await set({ amount: 100 });
    await run('saveReceipt');
    await run('confirmReceipt');
    await run('retry');
    expect(screen.lost()).not.toBeNull();
  });

  it('an account that moved meanwhile: nothing saved, the new amounts and the reason are shown', async () => {
    const { set, run, pays, text } = await open();
    await set({ amount: 70000 });
    await run('saveReceipt');
    api.receive.mockRejectedValueOnce(refusal(409, 'RECEIPT_DUE_CHANGED'));
    api.account.mockResolvedValue({ ...ACCOUNT, balance: 50000, open: [{ ...ACCOUNT.open[0], due: 20000 }, ACCOUNT.open[1]] });
    await run('confirmReceipt');
    expect(text('error')).toContain('RECEIPT_DUE_CHANGED');
    expect(pays()).toEqual([20000, 30000]);
    expect(navigate).not.toHaveBeenCalled();
  });

  it('a stored receipt with other content is opened with that said', async () => {
    api.receive.mockResolvedValue({ ...ANSWER, alreadySaved: true, different: true });
    const { set, run } = await open();
    await set({ amount: 100 });
    await run('saveReceipt');
    await run('confirmReceipt');
    expect(navigate).toHaveBeenCalledWith(['/udhaar/receipts', 77], expect.objectContaining({ state: { receiptDifferent: true } }));
  });

  it('paying credit back: only what the customer has, with a reason, and no list of bills', async () => {
    api.account.mockResolvedValue({ ...ACCOUNT, balance: -5000, open: [] });
    const { set, run, root, text } = await open(true);
    expect(root.querySelector('[data-cf-part="openBills"]')).toBeNull();
    await set({ amount: 5000.01, note: 'asked for it' });
    await run('saveReceipt');
    expect(text('error')).toContain('PAY_BACK_ONLY_CREDIT(5,000.00)');
    await set({ amount: 5000 });
    await run('saveReceipt');
    await run('confirmReceipt');
    expect(api.payBack.mock.calls[0][0]).toMatchObject({ partyId: 5, amount: '5000.00', note: 'asked for it' });
    expect(api.payBack.mock.calls[0][0]).not.toHaveProperty('bills');
  });
});
