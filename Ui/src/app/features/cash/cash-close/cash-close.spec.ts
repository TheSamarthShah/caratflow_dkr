import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { SessionService } from '../../../core/auth/session.service';
import { MessageService } from '../../../core/services/message.service';
import { OldGoldApi } from '../../old-gold/old-gold-api';
import { CashApi, CashCount, CashCountRequest, CashCountResult, CashDayState } from '../cash-api';
import { CashClose } from './cash-close';

const NO_MONEY_BACK = { moneyBack: 0, moneyBackUndone: 0, moneyBackToday: 0, moneyBackUndoneToday: 0 };
const STATE: CashDayState = {
  day: '2026-12-24', today: '2026-12-24', closableDays: ['2026-12-24', '2026-12-23'], fromDay: '2026-12-24',
  lastClosing: { day: '2026-12-23', by: 'Asha', at: '2026-12-23T14:00:00Z' }, closed: null, openingAllowed: false,
  counts: 0, latestCount: null, todaysCashBills: 0, todaysCashReceipts: 0, suppliers: { paid: 0, takenBack: 0, paidToday: 0, takenBackToday: 0, ...NO_MONEY_BACK },
};
// An expected amount no other number on the page can look like.
const COUNT: CashCount = {
  id: 7, businessDay: '2026-12-24', countNo: 1, notes500: 10, notes200: 0, notes100: 3, notes50: 0, notes20: 0, notes10: 0, coins: 12.5,
  counted: 5312.5, fromDay: '2026-12-24', prevClosingId: 3, prevDay: '2026-12-23', opening: 2000, late: 0, billsCash: 98765.43,
  refundsCash: 0, otherIn: 0, otherOut: 0, receiptsIn: 0, receiptsOut: 0, suppliersOut: 0, suppliersIn: 0, expected: 100765.43, difference: -95452.93, cardTotal: 0, upiTotal: 0, bankTotal: 0,
  chequeTotal: 0, cardSlip: null, upiSlip: null, createdAt: '2026-12-24T14:30:00Z', createdBy: 'Ravi',
};
const RESULT: CashCountResult = {
  count: COUNT, limit: 100, reasonNeeded: true, firstDifference: null, entriesAfterFirstCount: [], suppliersAfterFirstCount: [],
  sinceCount: { bills: 0, refunds: 0, entries: 0, receipts: 0, suppliers: 0, moneyBack: 0 }, alreadySaved: false,
};
const EXPECTED_TEXT = '1,00,765.43';
const api = { day: vi.fn(), count: vi.fn(), close: vi.fn() };
const oldGold = { waiting: vi.fn() };
let can = false;

beforeEach(() => {
  can = false;
  oldGold.waiting.mockReset().mockResolvedValue([]);
  api.day.mockReset().mockResolvedValue(STATE);
  api.count.mockReset().mockResolvedValue(RESULT);
  api.close.mockReset();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]), { provide: CashApi, useValue: api },
      { provide: OldGoldApi, useValue: oldGold },
      { provide: SessionService, useValue: { can: () => can, session: signal({ branchName: 'Main' }), accessToken: signal(null) } },
    ],
  });
  const messages = TestBed.inject(MessageService);
  const resolve = messages.resolve.bind(messages);
  vi.spyOn(messages, 'resolve').mockImplementation((code, params, field) =>
    ({ ...resolve(code, params, field), text: params ? `${code}(${Object.values(params).join('|')})` : code }));
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 4; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
async function open() {
  const fixture = TestBed.createComponent(CashClose);
  await settle(fixture);
  return fixture;
}
const page = (f: ComponentFixture<CashClose>) => f.nativeElement as HTMLElement;
const send = async (f: ComponentFixture<CashClose>) => {
  await TestBed.inject(ScreenActionRegistry).run('send');
  await settle(f);
};

describe('CashClose: the blind count (D21)', () => {
  it('neither sends nor shows an expected amount before the count is answered', async () => {
    const f = await open();
    expect(f.componentInstance.phase()).toBe('count');
    expect(page(f).querySelector('[data-cf-field="cash.expected"]')).toBeNull();
    expect(page(f).querySelector('[data-cf-field="cash.difference"]')).toBeNull();
    expect(page(f).textContent).not.toContain('CASH_EXPECTED');

    f.componentInstance.countValue.set({ notes500: 10, notes100: 3, coins: 12.5 });
    await settle(f);
    // Still nothing while the request is on its way.
    let answer!: (r: CashCountResult) => void;
    api.count.mockReturnValueOnce(new Promise<CashCountResult>((r) => (answer = r)));
    const sent = TestBed.inject(ScreenActionRegistry).run('send');
    await settle(f);
    expect(page(f).querySelector('[data-cf-field="cash.expected"]')).toBeNull();
    expect(page(f).textContent).not.toContain(EXPECTED_TEXT);

    const body = api.count.mock.calls[0][0] as CashCountRequest;
    expect(Object.keys(body).sort()).toEqual(
      ['cardSlip', 'coins', 'countKey', 'day', 'notes10', 'notes100', 'notes20', 'notes200', 'notes50', 'notes500', 'upiSlip'].sort());
    expect(body).toMatchObject({ day: '2026-12-24', notes500: 10, notes100: 3, notes200: 0, coins: '12.50', cardSlip: null });

    answer(RESULT);
    await sent;
    await settle(f);
    expect(f.componentInstance.phase()).toBe('result');
    expect(page(f).querySelector('[data-cf-field="cash.expected"]')?.textContent).toContain(EXPECTED_TEXT);
    expect(page(f).querySelector('[data-cf-field="cash.difference"]')?.textContent).toContain('-95,452.93');
    expect(page(f).querySelector('[data-cf-field="cash.reasonNeeded"]')).not.toBeNull();
  });

  it('counting again hides the expected amount until the new count is answered, and uses a new key', async () => {
    const f = await open();
    await send(f);
    expect(page(f).querySelector('[data-cf-field="cash.expected"]')).not.toBeNull();
    await TestBed.inject(ScreenActionRegistry).run('again');
    await settle(f);
    expect(page(f).querySelector('[data-cf-field="cash.expected"]')).toBeNull();
    expect(page(f).textContent).not.toContain(EXPECTED_TEXT);
    await send(f);
    const [first, second] = api.count.mock.calls.map((c) => (c[0] as CashCountRequest).countKey);
    expect(first).not.toBe(second);
  });

  it('a lost answer shows nothing expected, and Alt+R sends the same count key again', async () => {
    const f = await open();
    api.count.mockRejectedValueOnce(new HttpErrorResponse({ status: 0 }));
    await send(f);
    expect(f.componentInstance.phase()).toBe('count');
    expect(page(f).querySelector('[data-cf-field="cash.expected"]')).toBeNull();
    expect(page(f).querySelector('[data-cf-field="cash.error"]')?.textContent).toContain('CASH_SEND_AGAIN');
    await TestBed.inject(ScreenActionRegistry).run('retry');
    await settle(f);
    const [first, again] = api.count.mock.calls.map((c) => (c[0] as CashCountRequest).countKey);
    expect(again).toBe(first);
    expect(f.componentInstance.phase()).toBe('result');
  });

  it('shows cash received on udhaar as its own line, only when there was some (D24)', async () => {
    const f = await open();
    await send(f);
    expect(page(f).querySelector('[data-cf-field="cash.receiptsIn"]')).toBeNull();
    f.componentInstance.result.set({ ...RESULT, count: { ...COUNT, receiptsIn: 25000, receiptsOut: 500 } });
    await settle(f);
    expect(page(f).querySelector('[data-cf-field="cash.receiptsIn"]')?.textContent).toContain('25,000.00');
    expect(page(f).querySelector('[data-cf-field="cash.receiptsOut"]')?.textContent).toContain('500.00');
  });

  it('says before the count how many cash payments to suppliers there were, never how much (D27)', async () => {
    let f = await open();
    expect(page(f).querySelector('[data-cf-field="cash.suppliers"]')).toBeNull();
    f.destroy();
    api.day.mockResolvedValue({ ...STATE, lastClosing: null, suppliers: { paid: 3, takenBack: 1, paidToday: 2, takenBackToday: 0, ...NO_MONEY_BACK } });
    f = await open();
    expect(page(f).querySelector('[data-cf-field="cash.suppliers"]')?.textContent).toContain('CASH_SUPPLIERS_SO_FAR(3|1)');
    expect(page(f).querySelector('[data-cf-field="cash.todaysSuppliers"]')?.textContent).toContain('CASH_TODAYS_SUPPLIERS_NOT_IN(2|0)');
  });

  it('shows cash paid to suppliers as its own line, and what was paid after the first count without a name', async () => {
    const f = await open();
    await send(f);
    expect(page(f).querySelector('[data-cf-field="cash.suppliersOut"]')).toBeNull();
    f.componentInstance.result.set({ ...RESULT, count: { ...COUNT, suppliersOut: 12000, suppliersIn: 500 }, suppliersAfterFirstCount: [
      { id: 0, isMoneyBack: false, day: '2026-12-24', paymentNo: null, amount: -8000, createdAt: '2026-12-24T14:40:00Z', createdBy: 'Meena', afterFirstCount: true, afterClosing: false },
      { id: 0, isMoneyBack: true, day: '2026-12-24', paymentNo: null, amount: 500, createdAt: '2026-12-24T14:45:00Z', createdBy: 'Meena', afterFirstCount: true, afterClosing: false }] });
    await settle(f);
    expect(page(f).querySelector('[data-cf-field="cash.suppliersOut"]')?.textContent).toContain('12,000.00');
    expect(page(f).querySelector('[data-cf-field="cash.suppliersIn"]')?.textContent).toContain('500.00');
    expect(page(f).querySelector('[data-cf-field="cash.afterFirstCount"]')?.textContent).toContain('CASH_SUPPLIER_PAID −8,000.00 Meena · 24/12/2026 20:10');
    expect(page(f).querySelector('[data-cf-field="cash.afterFirstCount"]')?.textContent).toContain('CASH_MONEY_BACK +500.00 Meena');
  });

  it('says before the count how often suppliers gave cash back, never how much, and tells what came after it', async () => {
    api.day.mockResolvedValue({ ...STATE, lastClosing: null, suppliers: { ...STATE.suppliers, moneyBack: 2, moneyBackUndone: 1, moneyBackToday: 1 } });
    const f = await open();
    expect(page(f).querySelector('[data-cf-field="cash.suppliers"]')).toBeNull();
    expect(page(f).querySelector('[data-cf-field="cash.moneyBack"]')?.textContent).toContain('CASH_MONEY_BACK_SO_FAR(2|1)');
    expect(page(f).querySelector('[data-cf-field="cash.todaysMoneyBack"]')?.textContent).toContain('CASH_TODAYS_MONEY_BACK_NOT_IN(1|0)');
  });

  it('the card and UPI sums hold bills and receipts, and say so (D24)', async () => {
    const f = await open();
    expect(page(f).querySelector('[data-cf-field="cash.todayNote"]')?.textContent).toContain('CASH_TODAY_NOTE_ALL');
    f.componentInstance.result.set(null);
    await send(f);
    f.componentInstance.result.set({ ...RESULT, count: { ...COUNT, upiTotal: 80000, upiSlip: 80000 } });
    await settle(f);
    expect(page(f).textContent).toContain('CASH_DAY_SUM_ALL');
  });

  it('names bills that came after the count once, then closes on F9 again', async () => {
    const f = await open();
    await send(f);
    api.day.mockResolvedValue({ ...STATE, counts: 1, latestCount: { ...RESULT, sinceCount: { bills: 2, refunds: 0, entries: 1, receipts: 3, suppliers: 4, moneyBack: 0 } } });
    api.close.mockResolvedValue({ closing: { id: 9, businessDay: '2026-12-24', countId: 7, reason: 'x', takenOut: 0, carriedForward: 5312.5,
      createdAt: '2026-12-24T14:40:00Z', createdBy: 'Ravi' }, count: RESULT, alreadyClosed: false });
    f.componentInstance.closeValue.set({ reason: 'short, checking' });
    await send(f);
    expect(api.close).not.toHaveBeenCalled();
    expect(page(f).querySelector('[data-cf-field="cash.sinceCount"]')?.textContent).toContain('CASH_SINCE_COUNT(2|0|1)');
    expect(page(f).querySelector('[data-cf-field="cash.sinceCount"]')?.textContent).toContain('CASH_SINCE_COUNT_RECEIPTS(3)');
    expect(page(f).querySelector('[data-cf-field="cash.sinceCount"]')?.textContent).toContain('CASH_SINCE_COUNT_SUPPLIERS(4)');
    await send(f);
    expect(api.close).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ countId: 7, reason: 'short, checking', toBank: null }));
    expect(f.componentInstance.phase()).toBe('closed');
  });
});

describe('CashClose: old gold not handed over (D22)', () => {
  it('names the packets, at most five, and never stops the closing when they can not be read', async () => {
    can = true;
    oldGold.waiting.mockResolvedValue([1, 2, 3, 4, 5, 6].map((n) => ({ id: n, lotNo: `MAIN/2627/00000${n}-1` })));
    const f = await open();
    const text = page(f).querySelector('[data-cf-field="cash.oldGold"]')?.textContent;
    expect(text).toContain('CASH_OLD_GOLD_WAITING(6|');
    expect(text).toContain('000005-1, …');

    oldGold.waiting.mockRejectedValue(new HttpErrorResponse({ status: 0 }));
    const g = await open();
    expect(page(g).querySelector('[data-cf-field="cash.oldGold"]')).toBeNull();
    expect([g.componentInstance.phase(), g.componentInstance.error()]).toEqual(['count', null]);
  });
});
