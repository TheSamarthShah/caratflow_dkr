import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, signal, Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { CanMatchFn, provideRouter, Router, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../cf-ui.providers';
import { Permission, PermissionName } from '../../core/auth/permissions';
import { SessionService } from '../../core/auth/session.service';
import { AccountPage } from './account/account';
import { Owing } from './owing/owing';
import { ReceiptView } from './receipt-view/receipt-view';
import { Account, AccountLine, Receipt, UdhaarApi } from './udhaar-api';
import { ACCOUNT_CUSTOMER, receiptForm } from './udhaar.defs';
import { UDHAAR_ROUTES } from './udhaar.routes';

const line = (id: number, over: Partial<AccountLine>): AccountLine => ({
  id, day: '2026-12-01', kind: 'BILL', docNo: `MAIN/2627/00000${id}`, mode: null, branchName: 'Main', amount: 60000, balance: 60000, invoiceId: null,
  receiptId: null, correctsId: null, correctedById: null, owedSince: null, note: null, createdAt: '2026-12-01T06:00:00Z', createdBy: 'Ravi', cashPart: 0, ...over,
});
const ACCOUNT: Account = {
  partyId: 5, partyCode: 'P001', name: 'Meena Shah', phone: '9876543210', address: null, creditLimit: 100000, balance: 35000, today: '2026-12-25',
  lines: [line(1, { invoiceId: 42 }), line(2, { kind: 'RECEIPT', mode: 'CASH', amount: -25000, balance: 35000, receiptId: 9 }), line(3, { branchName: 'City' })],
  open: [], samePhone: [],
};
const RECEIPT: Receipt = {
  id: 9, receiptNo: 'MAIN/R/2627/000001', receiptDate: '2026-12-25', kind: 'RECEIPT', direction: 'IN', partyId: 5, partyName: 'Meena Shah',
  partyPhone: '9876543210', mode: 'CASH', amount: 25000, reference: null, note: null, correctsId: null, correctsNo: null, correctedById: null,
  correctedByNo: null, balanceAfter: 35000, parts: [{ entryId: 1, kind: 'BILL', docNo: 'MAIN/2627/000001', since: '2026-12-01', amount: 25000 }],
  seller: { name: 'Shree Jewellers', legalName: null, address: '1 MG Road', phone: null, stateCode: '24', gstin: null, bisNo: null },
  createdAt: '2026-12-25T06:30:00Z', createdBy: 'Ravi', copies: 0,
};
const LOST = { success: false, data: null, traceId: 't', timestamp: '', status: 0, messages: [] };

const api = { account: vi.fn(), saveOpening: vi.fn(), correctOpening: vi.fn(), receipt: vi.fn(), print: vi.fn(), correct: vi.fn(), owing: vi.fn() };
let permissions: Set<PermissionName>;
let signedIn = true;
let navigate: ReturnType<typeof vi.spyOn>;

beforeEach(() => {
  permissions = new Set(Object.values(Permission));
  signedIn = true;
  for (const f of Object.values(api)) f.mockReset();
  api.account.mockResolvedValue(ACCOUNT);
  api.receipt.mockResolvedValue(RECEIPT);
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([], withComponentInputBinding()), { provide: UdhaarApi, useValue: api },
      { provide: SessionService, useValue: { signedIn: () => signedIn, can: (p: PermissionName) => permissions.has(p), session: signal({ branchName: 'Main' }), accessToken: signal(null) } },
    ],
  });
  navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
async function open<T>(type: Type<T>, id?: string) {
  const fixture = TestBed.createComponent(type);
  if (id) fixture.componentRef.setInput('id', id);
  await settle(fixture);
  const root = fixture.nativeElement as HTMLElement;
  const run = async (action: string) => {
    await TestBed.inject(ScreenActionRegistry).run(action);
    await settle(fixture);
  };
  const enabled = (action: string) => !!TestBed.inject(ScreenActionRegistry).actions().find((a) => a.id === action)?.enabled();
  const text = (name: string) => root.querySelector(`[data-cf-field="${name}"]`)?.textContent?.replace(/\s+/g, ' ').trim();
  return { fixture, page: fixture.componentInstance, root, run, enabled, text, settle: () => settle(fixture) };
}

describe('AccountPage (D24)', () => {
  it('shows the running balance; Enter opens this branch\'s bill or receipt, never another branch\'s', async () => {
    const { page, root } = await open(AccountPage, '5');
    expect(page.rows().map((r) => [r['owed'], r['paid']])).toEqual([[60000, null], [null, 25000], [60000, null]]);
    expect(root.querySelectorAll('[data-cf-field="paper.lines"] tbody tr')).toHaveLength(3);
    page.open({ id: 1 });
    expect(navigate).toHaveBeenLastCalledWith(['/sales/bill', 42]);
    page.open({ id: 2 });
    expect(navigate).toHaveBeenLastCalledWith(['/udhaar/receipts', 9]);
    page.open({ id: 3 });
    expect(navigate).toHaveBeenCalledTimes(2);
    expect(page.notice()).toContain('ACCOUNT_OTHER_BRANCH_DOC');
  });

  it('the customer must be picked here: the hint has no "leave empty for a walk-in"', () => {
    const hints = [ACCOUNT_CUSTOMER, receiptForm(false), receiptForm(true)].map((e) => e.fields.find((f) => f.name === 'partyId')?.hint);
    expect(hints).toEqual(['ACCOUNT_PARTY_HINT', 'ACCOUNT_PARTY_HINT', 'ACCOUNT_PARTY_HINT']);
  });

  it('on paper the headings of amounts stand over the amounts', async () => {
    api.account.mockResolvedValue({ ...ACCOUNT, open: [{ id: 1, kind: 'BILL', docNo: 'X/1', branchName: 'Main', since: '2026-12-01', days: 24, amount: 60000, due: 35000 }] });
    const { root } = await open(AccountPage, '5');
    for (const [table, count] of [['lines', 3], ['open', 2]] as const) {
      const rows = [...root.querySelectorAll(`[data-cf-field="paper.${table}"] tr`)].slice(0, 2);
      const [head, first] = rows.map((r) => [...r.children].map((c) => c.classList.contains('num')));
      expect(head).toEqual(first);
      expect(head.filter(Boolean)).toHaveLength(count);
    }
  });

  it('AUDITOR only looks: no receipt, no paying back, no opening balance', async () => {
    permissions = new Set<PermissionName>([Permission.udhaarView, Permission.udhaarList]);
    const { enabled } = await open(AccountPage, '5');
    expect(['receive', 'payBack', 'opening'].map(enabled)).toEqual([false, false, false]);
    expect(enabled('print')).toBe(true);
  });

  it('credit is paid back only when there is some', async () => {
    expect((await open(AccountPage, '5')).enabled('payBack')).toBe(false);
    api.account.mockResolvedValue({ ...ACCOUNT, balance: -100 });
    expect((await open(AccountPage, '5')).enabled('payBack')).toBe(true);
  });

  it('an opening balance: entered once; a lost answer keeps the form and the same F9 sends it again', async () => {
    const { page, run, settle: calm } = await open(AccountPage, '5');
    await run('opening');
    expect(page.opening()).toBe('enter');
    page.openingValue.set({ side: 'ADVANCE', amount: 5000, cash: 2000, since: '2026-04-01', note: ' old book ' });
    await calm();
    api.saveOpening.mockRejectedValueOnce(LOST).mockResolvedValueOnce(ACCOUNT);
    await run('saveOpening');
    expect(page.opening()).toBe('enter');
    expect(page.error()).toContain('OPENING_UNKNOWN');
    await run('saveOpening');
    expect(api.saveOpening.mock.calls[1]).toEqual(api.saveOpening.mock.calls[0]);
    expect(api.saveOpening.mock.calls[0]).toEqual([5, { owes: false, amount: '5000.00', since: '2026-04-01', note: 'old book', cash: '2000.00' }]);
    expect(page.opening()).toBeNull();
  });

  it('an advance is not saved until its cash part is typed; a debt has none', async () => {
    const { page, run, root, settle: calm } = await open(AccountPage, '5');
    await run('opening');
    expect(root.querySelector('[data-cf-part="opening"] [data-cf-field="cash"]')).toBeNull();
    page.openingValue.set({ side: 'ADVANCE', amount: 5000, since: '2026-04-01' });
    await calm();
    expect(root.querySelector('[data-cf-part="opening"] [data-cf-field="cash"]')).not.toBeNull();
    await run('saveOpening');
    expect(api.saveOpening).not.toHaveBeenCalled();
    page.openingValue.set({ side: 'OWES', amount: 5000, since: '2026-04-01', cash: 2000 });
    await calm();
    api.saveOpening.mockResolvedValue(ACCOUNT);
    await run('saveOpening');
    expect(api.saveOpening.mock.calls[0][1]).toMatchObject({ owes: true, cash: null });
  });

  it('with a valid opening balance the same key takes it back, with a reason', async () => {
    api.account.mockResolvedValue({ ...ACCOUNT, lines: [line(1, { kind: 'OPENING', docNo: null, owedSince: '2026-04-01' })] });
    const { page, run } = await open(AccountPage, '5');
    await run('opening');
    expect(page.opening()).toBe('correct');
    await run('saveOpening');
    expect(api.correctOpening).not.toHaveBeenCalled(); // no reason yet
  });
});

describe('ReceiptView (D24)', () => {
  it('prints what was stored: number, customer, amount in figures and words, bills and the balance after it', async () => {
    const { text, root } = await open(ReceiptView, '9');
    expect(text('receipt.no')).toBe('MAIN/R/2627/000001');
    expect(text('receipt.amount')).toBe('₹ 25,000.00');
    expect(text('receipt.words')).toBe('Rupees Twenty-Five Thousand Only');
    expect(text('receipt.parts')).toContain('MAIN/2627/000001');
    expect(text('receipt.balance')).toContain('RECEIPT_BALANCE_AFTER');
    expect(root.querySelector('[data-cf-field="receipt.correctedBy"]')).toBeNull();
  });

  it('many bills stand in two columns, and the signature never stands alone: its number and balance go with it', async () => {
    const few = await open(ReceiptView, '9');
    expect(few.root.querySelector('.urec-bills--two')).toBeNull();
    const parts = Array.from({ length: 12 }, (_, i) => ({ ...RECEIPT.parts[0], entryId: i + 1 }));
    api.receipt.mockResolvedValue({ ...RECEIPT, parts });
    const { root } = await open(ReceiptView, '9');
    expect(root.querySelectorAll('.urec-bills--two tr')).toHaveLength(12);
    const end = root.querySelector('.urec-end')!;
    expect(end.querySelector('[data-cf-field="receipt.balance"]')).not.toBeNull();
    expect(end.querySelector('.urec-sign')?.textContent).toContain(RECEIPT.receiptNo);
  });

  it('nothing of the screen\'s card is printed', async () => {
    await open(ReceiptView, '9');
    const css = [...document.querySelectorAll('style')].map((s) => s.textContent).join('');
    expect(css).toMatch(/@media print\s*\{\s*\.urec-paper[^}]*border: 0;[^}]*box-shadow: none/);
  });

  it('taken back: says NOT VALID on the paper and can\'t be taken back again; a correction neither', async () => {
    api.receipt.mockResolvedValue({ ...RECEIPT, correctedById: 10, correctedByNo: 'MAIN/R/2627/000002' });
    const first = await open(ReceiptView, '9');
    expect(first.text('receipt.correctedBy')).toContain('RECEIPT_CORRECTED_BY');
    expect(first.enabled('correct')).toBe(false);
  });

  it('a cashier has no "take back"', async () => {
    permissions.delete(Permission.udhaarCorrect);
    expect((await open(ReceiptView, '9')).enabled('correct')).toBe(false);
  });

  it('a lost answer to a correction: the same key again', async () => {
    const { page, run, settle: calm } = await open(ReceiptView, '9');
    await run('correct');
    page.note.set({ note: 'cheque bounced' });
    await calm();
    api.correct.mockRejectedValueOnce(LOST).mockRejectedValueOnce({ ...LOST, status: 401 }).mockResolvedValueOnce({ receipt: { ...RECEIPT, id: 10 }, alreadySaved: true, different: false });
    await run('sendCorrection');
    expect(page.lost()).toBe(true);
    await run('sendCorrection');
    expect(page.lost()).toBe(true); // signed out meanwhile: the first try may still be stored
    await run('sendCorrection');
    expect(api.correct.mock.calls[2]).toEqual(api.correct.mock.calls[0]);
    expect(navigate).toHaveBeenCalledWith(['/udhaar/receipts', 10], expect.anything());
  });
});

describe('ReceiptView: printing (migration 129)', () => {
  /** What was on the paper each time the browser's print dialog opened. */
  let papers: string[];
  beforeEach(() => {
    papers = [];
    vi.spyOn(window, 'print').mockImplementation(() => {
      papers.push(document.querySelector('.cf-print-host')!.textContent!.replace(/\s+/g, ' '));
      window.dispatchEvent(new Event('afterprint'));
    });
  });
  const copy = (n: number, over: Partial<Receipt> = {}) => ({ copyNo: n, printedAt: '2026-12-26T09:00:00Z', printedBy: 'Meena', receipt: { ...RECEIPT, copies: n, ...over } });

  it('the first print says "Original"; a later one "Reprint", when and by whom; the screen shows neither', async () => {
    api.print.mockResolvedValueOnce(copy(1)).mockResolvedValueOnce(copy(2));
    const { run, text } = await open(ReceiptView, '9');
    await run('print');
    expect(papers[0]).toContain('PRINT_RECEIPT_ORIGINAL');
    expect(papers[0]).not.toContain('PRINT_REPRINT');
    await run('print');
    expect(papers[1]).toContain('PRINT_REPRINT');
    expect(papers[1]).toContain('PRINT_PRINTED_AT');
    expect(papers[1]).not.toContain('PRINT_RECEIPT_ORIGINAL');
    expect(text('receipt.copy')).toBeUndefined();
    expect(api.print).toHaveBeenCalledTimes(2);
  });

  it('no answer: nothing is printed, and it says so', async () => {
    api.print.mockRejectedValue(LOST);
    const { page, run, enabled } = await open(ReceiptView, '9');
    await run('print');
    expect(papers).toEqual([]);
    expect(page.error()).toContain('BILL_PRINT_NO_ANSWER');
    expect(enabled('print')).toBe(true);
  });

  it('taken back meanwhile: the paper says NOT VALID', async () => {
    api.print.mockResolvedValue(copy(2, { correctedById: 10, correctedByNo: 'MAIN/R/2627/000002' }));
    const { run } = await open(ReceiptView, '9');
    await run('print');
    expect(papers[0]).toContain('RECEIPT_CORRECTED_BY');
  });

  it('who may not take money may not print a receipt', async () => {
    permissions.delete(Permission.udhaarReceive);
    const { enabled, root } = await open(ReceiptView, '9');
    expect(enabled('print')).toBe(false);
    expect(root.querySelector('[data-cf-action="print"]')).toBeNull();
  });

  it('the browser\'s own print menu gets one line, until the page is left', async () => {
    const { fixture } = await open(ReceiptView, '9');
    expect(document.body.classList.contains('cf-bill-screen')).toBe(true);
    expect(document.body.style.getPropertyValue('--cf-print-fallback')).toContain('RECEIPT_PRINT_USE_BUTTON');
    fixture.destroy();
    expect(document.body.classList.contains('cf-bill-screen')).toBe(false);
  });
});

describe('Owing (D24)', () => {
  it('customers with credit: asked for by the filter, with their own headings', async () => {
    api.owing.mockResolvedValue({
      rows: [{ partyId: 6, partyCode: 'P002', name: 'Asha', phone: null, owes: 700, since: '2026-12-01', days: 25, lastPaid: null }],
      customers: 1, total: 700, today: '2026-12-26',
    });
    const { page, root, settle: calm, run, text } = await open(Owing);
    expect(root.textContent).toContain('OWING_OWES');
    page.filterValue.set({ side: 'CREDIT' });
    await calm();
    await run('search');
    expect(api.owing).toHaveBeenLastCalledWith({ credit: true, text: null, minDays: null, page: { index: 0, size: 50 } });
    expect(text('owing.sum')).toContain('OWING_CREDIT_SUM');
    expect(root.querySelector('[data-cf-part="owing"]')!.textContent).toContain('OWING_CREDIT');
  });

  it('asks the server for one page, shows the sum of everyone, and Enter opens the account', async () => {
    api.owing.mockResolvedValue({
      rows: [{ partyId: 5, partyCode: 'P001', name: 'Meena Shah', phone: '9876543210', owes: 35000, since: '2026-11-01', days: 54, lastPaid: null }],
      customers: 120, total: 4500000, today: '2026-12-25',
    });
    const { page, root, text } = await open(Owing);
    expect(api.owing).toHaveBeenCalledExactlyOnceWith({ credit: false, text: null, minDays: null, page: { index: 0, size: 50 } });
    expect(page.sum()).toEqual({ customers: 120, total: '45,00,000.00', day: '25/12/2026' });
    expect(text('owing.sum')).toBeDefined();
    expect(root.textContent).toContain('Meena Shah');
    page.open({ partyId: 5 });
    expect(navigate).toHaveBeenCalledWith(['/udhaar/account', 5]);
  });
});

describe('a typed address (D24)', () => {
  @Component({ template: 'nothing here', selector: 'app-nowhere' })
  class Nowhere {}

  /** What the address shows: the page's element, or app-nowhere for the frame's '**' route. */
  async function shown(url: string) {
    TestBed.inject(Router).resetConfig([{ path: 'udhaar', children: UDHAAR_ROUTES }, { path: '**', component: Nowhere }]);
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    return harness.routeNativeElement?.tagName.toLowerCase();
  }
  const CASHIER = [Permission.udhaarView, Permission.udhaarGive, Permission.udhaarReceive];

  it.each([
    ['/udhaar/owing', 'app-nowhere'],
    ['/udhaar/pay-back/new', 'app-nowhere'],
    ['/udhaar/receipt/new', 'app-receipt-entry'],
    ['/udhaar/account', 'app-account'],
    ['/udhaar/receipts/9', 'app-receipt-view'],
  ])('cashier: %s shows %s, and nobody is asked for the list', async (url, element) => {
    permissions = new Set<PermissionName>(CASHIER);
    expect(await shown(url)).toBe(element);
    expect(api.owing).not.toHaveBeenCalled();
  });

  it('a manager gets "Who owes"', async () => {
    api.owing.mockResolvedValue({ rows: [], customers: 0, total: 0, today: '2026-12-25' });
    expect(await shown('/udhaar/owing')).toBe('app-owing');
  });

  it('an auditor gets no receipt to write', async () => {
    permissions = new Set<PermissionName>([Permission.udhaarView, Permission.udhaarList]);
    expect(await shown('/udhaar/receipt/new')).toBe('app-nowhere');
  });

  it('signed out, the address still matches, so that the frame can ask to sign in and come back', () => {
    signedIn = false;
    permissions = new Set();
    const guards = UDHAAR_ROUTES.flatMap((r) => (r.canMatch ?? []) as CanMatchFn[]);
    expect(guards).toHaveLength(6);
    for (const guard of guards) expect(TestBed.runInInjectionContext(() => (guard as () => unknown)())).toBe(true);
  });
});
