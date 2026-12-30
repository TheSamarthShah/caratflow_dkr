import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { SessionService } from '../../../core/auth/session.service';
import { MessageService } from '../../../core/services/message.service';
import { EstimatesState } from '../../sales/estimates/estimates.state';
import { PostedBillsState } from '../../sales/posted-bills/posted-bills.state';
import { SupplierListsState } from '../../purchases/supplier-lists.state';
import { SummaryApi, SummaryDayData, SummaryLine, SummaryLink } from '../summary-api';
import { SummaryDay } from './summary-day';

const DAY = '2027-06-11';
const line = (section: SummaryLine['section'], code: string, kind: SummaryLink['kind'], id: number | null = null, params = {}, list: SummaryLine['list'] = []): SummaryLine =>
  ({ section, code, params, list, link: { kind, from: section === 'LATE' ? '2027-06-10' : DAY, to: section === 'LATE' ? '2027-06-10' : DAY, id } });

const DATA: SummaryDayData = {
  day: DAY, previous: '2027-06-10', next: null, writtenAt: '2027-06-11T17:00:00Z', writtenBecause: 'TIME', comesAt: null, overdue: false,
  lateFrom: '2027-06-10', lateTo: '2027-06-10',
  lines: [
    line('ATTENTION', 'SUMMARY_NOT_CLOSED', 'CASH_DAYS'),
    line('ATTENTION', 'SUMMARY_VOID', 'BILL', 42, { no: 'MAIN/2728/000042', by: 'Ravi' }),
    line('LATE', 'SUMMARY_SALES', 'BILLS', null, { bills: 1 }),
    line('DAY', 'SUMMARY_RECEIVED', 'BILLS', null, {}, [
      { code: 'SUMMARY_PART_CASH', params: { amount: '1,000.00' } }, { code: 'SUMMARY_PART_UPI', params: { amount: '50.00' } }]),
    line('DAY', 'SUMMARY_REFUNDED', 'VOIDS'),
    line('DAY', 'SUMMARY_ESTIMATES', 'ESTIMATES'),
    line('DAY', 'SUMMARY_COUNT_COMPLETE', 'COUNT', 7),
    line('DAY', 'SUMMARY_CLOSED_EVEN', 'CASH_DAY'),
  ],
  voidReasons: { 42: 'Wrong piece' }, sendOn: true,
  message: { status: 'GIVEN_UP', tries: 9, nextTryAt: null, endedAt: '2027-06-12T17:00:00Z', error: 'X', body: 'Line 1\nLine 2' },
};
const api = { day: vi.fn() };

beforeEach(() => {
  api.day.mockReset().mockResolvedValue(DATA);
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]), { provide: SummaryApi, useValue: api },
      { provide: SessionService, useValue: { can: () => true, session: signal({ branchName: 'Main' }), accessToken: signal(null) } },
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
async function open(day?: string) {
  const fixture = TestBed.createComponent(SummaryDay);
  if (day) fixture.componentRef.setInput('day', day);
  await settle(fixture);
  return fixture;
}
const page = (f: ComponentFixture<SummaryDay>) => f.nativeElement as HTMLElement;

describe('SummaryDay (D23)', () => {
  it('shows attention first, then late, then the day; joined parts and the void reason from the bill', async () => {
    const f = await open();
    expect(api.day).toHaveBeenCalledWith(null); // no day in the address: the latest
    expect([...page(f).querySelectorAll('.sday-section')].map((s) => s.getAttribute('data-cf-part'))).toEqual(['ATTENTION', 'LATE', 'DAY', 'message']);
    expect(page(f).querySelector('[data-cf-part="LATE"] h3')!.textContent).toContain('SUMMARY_SECTION_LATE(10/06/2027)');
    expect(page(f).textContent).toContain('SUMMARY_RECEIVED(SUMMARY_PART_CASH(1,000.00), SUMMARY_PART_UPI(50.00)| (SUMMARY_PART_CASH');
    expect(page(f).querySelector('[data-cf-field="summary.voidReason"]')!.textContent).toBe('SUMMARY_VOID_REASON(Wrong piece)');
    expect(page(f).querySelector('[data-cf-part="message"]')!.classList).toContain('sday-attention'); // given up
    expect(page(f).querySelector('[data-cf-field="summary.message"]')!.textContent).toContain('SUMMARY_MESSAGE_GIVEN_UP(9|12/06/2027 22:30)');
  });

  it('every line links to the list behind it, and the lists open with the day already filled in', async () => {
    const f = await open(DAY);
    const links = [...page(f).querySelectorAll<HTMLAnchorElement>('a.sday-line')];
    expect(links.map((a) => a.getAttribute('href'))).toEqual(
      ['/cash/days', '/sales/bill/42', '/sales/bills', '/sales/bills', '/sales/bills', '/sales/estimates', '/stock/counts/7', `/cash/days/${DAY}`]);
    const bills = vi.spyOn(TestBed.inject(PostedBillsState), 'save');
    const estimates = vi.spyOn(TestBed.inject(EstimatesState), 'save');
    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    links.forEach((a) => a.click());
    expect(bills.mock.calls.map(([s]) => s.filters)).toEqual([
      { from: '2027-06-10', to: '2027-06-10' }, { from: DAY, to: DAY }, { from: DAY, to: DAY, status: 'VOID' }]);
    expect(estimates.mock.calls.map(([s]) => s.filters)).toEqual([{ from: DAY, to: DAY, neverBilled: true }]);
  });

  it('payments to suppliers: one opens, their day and the cheques open the payments list, what is due the due list (D27)', async () => {
    api.day.mockResolvedValue({ ...DATA, lines: [
      line('ATTENTION', 'SUMMARY_SUPPLIER_CASH', 'SUPPLIER_PAYMENT', 7), line('DAY', 'SUMMARY_SUPPLIERS_PAID', 'SUPPLIER_PAYMENTS'),
      line('DAY', 'SUMMARY_CHEQUES_SOON', 'SUPPLIER_CHEQUES'), line('DAY', 'SUMMARY_SUPPLIERS_SOON', 'SUPPLIER_DUE'),
      line('ATTENTION', 'SUMMARY_SUPPLIER_RETURN', 'SUPPLIER_RETURN', 70), line('ATTENTION', 'SUMMARY_RETURNS_TOTAL', 'SUPPLIER_RETURNS'), line('DAY', 'SUMMARY_RETURNS_WAITING', 'RETURNS_WAITING'),
    ] });
    const f = await open(DAY);
    const links = [...page(f).querySelectorAll<HTMLAnchorElement>('a.sday-line')];
    expect(links.map((a) => a.getAttribute('href'))).toEqual(['/purchases/payments/7', '/purchases/returns/70', '/purchases/returns',
      '/purchases/payments', '/purchases/payments', '/purchases/due', '/purchases/returns']);
    const save = vi.spyOn(TestBed.inject(SupplierListsState), 'save');
    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    links.forEach((a) => a.click());
    expect(save.mock.calls.map(([list, s]) => [list, s.filters])).toEqual([
      ['returns', { show: 'ALL', from: DAY, to: DAY }], ['payments', { show: 'DAYS', from: DAY, to: DAY }], ['payments', { show: 'CHEQUES' }], ['due', { show: 'BILL', allBranches: false }],
      ['returns', { show: 'WAITING' }]]);
  });

  it('goes to the day before; there is no day after today', async () => {
    const f = await open(DAY);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    expect(page(f).querySelector<HTMLButtonElement>('[data-cf-action="next"]')!.disabled).toBe(true);
    await TestBed.inject(ScreenActionRegistry).run('next');
    expect(navigate).not.toHaveBeenCalled();
    page(f).querySelector<HTMLButtonElement>('[data-cf-action="previous"]')!.click();
    expect(navigate).toHaveBeenCalledWith(['/summary', '2027-06-10']);
  });

  it.each([
    [{ comesAt: '22:30' }, 'SUMMARY_NOT_YET(22:30)'], [{ comesAt: '22:30', overdue: true }, 'SUMMARY_OVERDUE'], [{}, 'SUMMARY_NONE'],
  ])('a day without a summary says why: %o', async (extra, text) => {
    api.day.mockResolvedValue({ ...DATA, writtenAt: null, writtenBecause: null, lines: [], message: null, lateFrom: null, lateTo: null, ...extra });
    const f = await open(DAY);
    expect(page(f).querySelector('[data-cf-field="summary.missing"]')!.textContent).toContain(text);
    expect(page(f).querySelector('.sday-section')).toBeNull();
  });

  it('a failed load shows no other day\'s figures, and a slow old answer is ignored', async () => {
    const f = await open(DAY);
    api.day.mockRejectedValueOnce(new HttpErrorResponse({ status: 0 }));
    f.componentRef.setInput('day', '2027-06-10');
    await settle(f);
    expect(page(f).querySelector('[data-cf-field="summary.error"]')!.textContent).toContain('SUMMARY_LOAD_FAILED');
    expect(page(f).querySelector('.sday-section')).toBeNull();

    let slow!: (d: SummaryDayData) => void;
    api.day.mockReturnValueOnce(new Promise<SummaryDayData>((r) => (slow = r))).mockResolvedValueOnce({ ...DATA, day: '2027-06-08' });
    f.componentRef.setInput('day', '2027-06-09');
    await settle(f);
    f.componentRef.setInput('day', '2027-06-08');
    await settle(f);
    slow({ ...DATA, day: '2027-06-09' });
    await settle(f);
    expect(page(f).querySelector('[data-cf-field="summary.day"]')!.textContent).toBe('08/06/2027');
  });
});
