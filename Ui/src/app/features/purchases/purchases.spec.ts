import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal, Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router, withComponentInputBinding } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { CfConfirm } from '@cf/ui/templates';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../cf-ui.providers';
import { SessionService } from '../../core/auth/session.service';
import { SupplierAccountPage } from './account/account';
import { PurchaseBillPage } from './bill/bill';
import { PurchaseBills } from './bills/bills';
import { PurchaseEntry } from './entry/entry';
import { PurchaseApi, PurchaseBill, PurchaseLine, PurchaseSaveRequest } from './purchase-api';
import { amountOf, chargedFine, gstOf } from './purchase-math';

type Row = Record<string, unknown>;
const BILL: PurchaseBill = {
  id: 4, billNo: 'MAIN/P2627/000001', enteredOn: '2026-12-26', enteredBy: 'Ravi', supplierId: 9, supplierName: 'Shree', supplierGstin: '24X', supplierBillNo: 'A-12',
  supplierBillDate: '2026-12-20', payBy: null, goodsAmount: 620000, otherAmount: 0, gstAmount: 18600, gstKind: 'INTRA', roundOff: 0, totalAmount: 638600, note: null,
  pieces: 10, taggedPieces: 9, closedPieces: 0, returnedPieces: 0, netWt: 50, cancelledOn: null, cancelledBy: null, cancelReason: null,
};
const LINE: PurchaseLine = {
  id: 11, lineNo: 1, categoryName: 'Ring', purityCode: '22K', metalType: 'GOLD', pieces: 10, grossWt: 52.4, stoneWt: 2.4, netWt: 50, fineWt: 45.8, chargedPercent: 94,
  chargedFineWt: 47, ratePerGram: 13000, extraAmount: 9000, amount: 620000, taggedPieces: 9, taggedNetWt: 45.1, returnedPieces: 0, returnedNetWt: 0, closedOn: null, closedBy: null, closeReason: null, closedPieces: null,
};
const detail = (bill: Partial<PurchaseBill> = {}, line: Partial<PurchaseLine> = {}) => ({ bill: { ...BILL, ...bill }, lines: [{ ...LINE, ...line }], tags: [], returns: [] });
/** A failed call as the interceptor hands it on. */
const refusal = (status: number, code?: string, field: string | null = null) => ({
  success: false, data: null, traceId: 't', timestamp: '', status,
  messages: code ? [{ code, text: code, title: null, severity: 'ERROR', displayType: field ? 'INLINE' : 'DIALOG', field }] : [],
});

const api = { setup: vi.fn(), save: vi.fn(), list: vi.fn(), get: vi.fn(), cancel: vi.fn(), closeLine: vi.fn(), line: vi.fn(), account: vi.fn() };
const confirm = { ask: vi.fn(), discardChanges: vi.fn() };
let denied: string[] = [];

beforeEach(() => {
  denied = [];
  for (const f of [...Object.values(api), ...Object.values(confirm)]) f.mockReset();
  api.setup.mockResolvedValue({ today: '2026-12-26', gstPercent: 3 });
  api.save.mockResolvedValue({ detail: detail(), alreadySaved: false });
  api.list.mockResolvedValue({ today: '2026-12-26', bills: [BILL, { ...BILL, id: 5, cancelledOn: '2026-12-26' }] });
  api.get.mockResolvedValue(detail());
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([], withComponentInputBinding()), { provide: PurchaseApi, useValue: api },
      { provide: CfConfirm, useValue: confirm },
      { provide: SessionService, useValue: { signedIn: () => true, can: (p: string) => !denied.includes(p), session: () => ({ branchName: 'Main', role: 'MANAGER' }), accessToken: signal(null) } },
    ],
  });
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
async function open<T>(type: Type<T>, inputs: Row = {}) {
  const fixture = TestBed.createComponent(type);
  for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
  await settle(fixture);
  const registry = TestBed.inject(ScreenActionRegistry);
  const root = fixture.nativeElement as HTMLElement;
  return {
    page: fixture.componentInstance, settle: () => settle(fixture),
    run: async (id: string) => { await registry.run(id); await settle(fixture); },
    enabled: (id: string) => !!registry.actions().find((a) => a.id === id)?.enabled(),
    text: (field: string) => root.querySelector(`[data-cf-field="${field}"]`)?.textContent?.replace(/\s+/g, ' ').trim(),
  };
}

describe('purchase math: rounded where the server rounds', () => {
  const row = { grossWt: 52.4, stoneWt: 2.4, chargedPercent: 94, touchPercent: 91.6, ratePerGram: 13000, extraAmount: 9000 };
  it("the plan's example", () => {
    expect([chargedFine(row)?.toNumber(), amountOf(row)]).toEqual([47, 620000]);
    expect(gstOf(620000, 0, 3)?.toNumber()).toBe(18600);
  });
  it('without a charged percent the touch counts, without a rate nothing is worked out, half a paisa goes up', () => {
    expect(chargedFine({ ...row, chargedPercent: null })?.toNumber()).toBe(45.8);
    expect(amountOf({ ...row, ratePerGram: null })).toBeNull();
    // 1.005 g x 91.6 % = 0.92058 -> 0.921 g; x 100.005 = 92.104605 -> 92.10
    expect(amountOf({ grossWt: 1.005, touchPercent: 91.6, ratePerGram: 100.005 })).toBe(92.1);
  });
});

describe('PurchaseEntry (D27)', () => {
  async function typed(total = 638600) {
    const s = await open(PurchaseEntry);
    s.page.header().set({ supplierId: 9, supplierName: 'Shree', supplierBillNo: 'A-12', supplierBillDate: '2026-12-20' }, 'user');
    s.page.lines().addRow({
      categoryId: 1, categoryName: 'Ring', metalType: 'GOLD', purityId: 2, purityCode: '22K', touchPercent: 91.6, pieces: 10, grossWt: 52.4, stoneWt: 2.4,
      chargedPercent: 94, ratePerGram: 13000, extraAmount: 9000,
    });
    await s.settle();
    s.page.totals().set({ gstAmount: 18600, totalAmount: total }, 'user');
    await s.settle();
    return s;
  }

  it('works out the amount, compares with the paper, and sends the bill once', async () => {
    const s = await typed();
    expect(s.page.totals().value()).toMatchObject({ goodsAmount: 620000, expected: 638600 });
    expect([s.page.difference(), s.page.gstWarning()]).toEqual([null, null]);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await s.run('save');
    const body = api.save.mock.calls[0][0] as PurchaseSaveRequest;
    expect(body.saveKey).toMatch(/^[0-9a-f-]{36}$/);
    expect(body.header).toEqual({ supplierId: 9, supplierBillNo: 'A-12', supplierBillDate: '2026-12-20', payBy: null, note: null });
    expect(body.lines.add).toEqual([{ categoryId: 1, purityId: 2, pieces: 10, grossWt: 52.4, stoneWt: 2.4, chargedPercent: 94, ratePerGram: 13000, extraAmount: 9000, amount: 620000 }]);
    expect(body.totals).toMatchObject({ gstAmount: 18600, totalAmount: 638600 });
    expect(navigate).toHaveBeenCalledWith(['/purchases', 4], { replaceUrl: true });
    expect(s.page.hasUnsavedChanges()).toBe(false);
  });

  it('says how far the paper and the lines are apart, and what GST we would expect', async () => {
    const s = await typed(638000);
    expect(s.page.difference()).toBe('-600.00');
    s.page.totals().set({ gstAmount: 18000 }, 'user');
    await s.settle();
    expect([s.page.difference(), s.page.gstWarning()]).toEqual([null, { amount: '18,600.00', percent: 3 }]);
  });

  it("puts the server's messages at their boxes", async () => {
    const s = await typed();
    api.save.mockRejectedValueOnce(refusal(422, 'PURCHASE_BILL_EXISTS', 'header.supplierBillNo'));
    await s.run('save');
    expect(s.page.headerMessages()).toEqual([expect.objectContaining({ field: 'supplierBillNo', code: 'PURCHASE_BILL_EXISTS' })]);
    api.save.mockRejectedValueOnce(refusal(422, 'PURCHASE_AMOUNT_MISMATCH', 'lines.add[0].amount'));
    await s.run('save');
    expect([...s.page.lineErrors().values()]).toEqual([expect.objectContaining({ code: 'PURCHASE_AMOUNT_MISMATCH' })]);
  });

  it('a lost answer sends the very same bill again; leaving asks first', async () => {
    const s = await typed();
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    api.save.mockRejectedValueOnce(refusal(0));
    await s.run('save');
    expect([s.enabled('save'), s.enabled('retry'), s.page.hasUnsavedChanges()]).toEqual([false, true, true]);
    confirm.ask.mockResolvedValue(false);
    expect(await s.page.mayLeave()).toBe(false);
    await s.run('retry');
    expect(api.save.mock.calls[1][0]).toEqual(api.save.mock.calls[0][0]);
  });
});

describe('PurchaseBills, PurchaseBillPage and SupplierAccountPage (D27)', () => {
  it('opens with what still has to be tagged', async () => {
    const s = await open(PurchaseBills);
    expect(api.list).toHaveBeenCalledWith({ show: 'OPEN', from: null, to: null });
    expect(s.page.rows().map((r) => r['left'])).toEqual([1, 0]);
  });

  it('Alt+T tags the next piece of the first line that has one left', async () => {
    const s = await open(PurchaseBillPage, { id: '4' });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await s.run('tag');
    expect(navigate).toHaveBeenCalledWith(['/stock/tag/new'], { queryParams: { line: 11 } });
    expect(s.enabled('cancelBill')).toBe(false); // nine pieces are tagged
  });

  it('closes a line only with a reason, and then offers no more tags', async () => {
    const s = await open(PurchaseBillPage, { id: '4' });
    await s.run('close');
    await s.run('saveReason');
    expect(api.closeLine).not.toHaveBeenCalled();
    s.page.reason.set({ reason: ' one missing ' });
    await s.settle();
    api.closeLine.mockResolvedValue(detail({ closedPieces: 1 }, { closedOn: '2026-12-26', closedBy: 'Ravi', closeReason: 'one missing', closedPieces: 1 }));
    await s.run('saveReason');
    expect(api.closeLine).toHaveBeenCalledWith(11, 'one missing');
    expect([s.page.asking(), s.enabled('tag'), s.text('purchase.mark')]).toEqual([null, false, expect.stringContaining('PURCHASE_LINE_CLOSED_MARK')]);
  });

  it('tells when all pieces are tagged but lighter than the bill', async () => {
    api.get.mockResolvedValue(detail({ taggedPieces: 10 }, { taggedPieces: 10, taggedNetWt: 49.5 }));
    expect((await open(PurchaseBillPage, { id: '4' })).text('purchase.mark')).toContain('PURCHASE_LIGHTER');
    api.get.mockResolvedValue(detail({ taggedPieces: 10 }, { taggedPieces: 10, taggedNetWt: 49.95 })); // ten weighings may be 0.100 g off
    expect((await open(PurchaseBillPage, { id: '4' })).text('purchase.mark')).toBeUndefined();
  });

  it('what went back is no longer left: tagged, closed, returned and left explain every piece, and the bill is not cancelled', async () => {
    api.get.mockResolvedValue({
      ...detail({ taggedPieces: 0, returnedPieces: 3 }, { taggedPieces: 0, taggedNetWt: 0, returnedPieces: 3, returnedNetWt: 15 }),
      returns: [{ id: 70, returnNo: 'G1', day: '2026-12-28', pieces: 2, missingPieces: 1, amount: 1000, takenBackWith: null }],
    });
    const s = await open(PurchaseBillPage, { id: '4' });
    expect(s.page.view()!.explained).toEqual({ tagged: 0, closed: 0, returned: 3, left: 7, pieces: 10 });
    expect([s.page.rows()[0]['left'], s.page.rows()[0]['leftWt']]).toEqual([7, 35]);
    expect(s.text('purchase.return')).toContain('G1');
    expect(s.enabled('cancelBill')).toBe(false);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await s.run('goodsBack');
    expect(navigate).toHaveBeenCalledWith(['/purchases/return'], { queryParams: { supplier: 9, bill: 4 } });
  });

  it('the auditor looks and changes nothing', async () => {
    denied = ['purchase.edit'];
    const s = await open(PurchaseBillPage, { id: '4' });
    expect(['tag', 'close', 'cancelBill'].map(s.enabled)).toEqual([false, false, false]);
  });

  it("the account says what is owed and shows the customer's side beside it", async () => {
    api.account.mockResolvedValue({
      supplierId: 9, name: 'Shree', partyCode: 'P9', phone: null, today: '2026-12-26', balance: 638600, customerBalance: 5000, open: [],
      lines: [{ id: 1, day: '2026-12-26', kind: 'BILL', docNo: 'MAIN/P2627/000001', billId: null, branchName: 'Surat', supplierBillNo: 'A-12', payBy: null, amount: 638600, balance: 638600 }],
    });
    const s = await open(SupplierAccountPage, { id: '9' });
    expect([s.text('supplier.balance'), s.text('supplier.customer')].map((t) => !!t)).toEqual([true, true]);
    s.page.open({ billId: null, branchName: 'Surat' });
    expect(s.page.notice()).toContain('ACCOUNT_OTHER_BRANCH_DOC');
  });
});
