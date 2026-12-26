import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting, TestRequest } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { CfGrid } from '@cf/ui/grid';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../../../environments/environment';
import { provideCfUi } from '../../../cf-ui.providers';
import { SessionService } from '../../../core/auth/session.service';
import { PostedBills, PostedBillRow } from './posted-bills';
import { PostedBillsState } from './posted-bills.state';

const URL = `${environment.apiBaseUrl}/sales/invoices/list`;
const jwt = (claims: object) => `h.${btoa(JSON.stringify(claims)).replace(/=+$/, '')}.s`;
const CASHIER = jwt({ cid: '1', uid: 'cashier', bid: '1' });

const bill = (id: number): PostedBillRow => ({
  id, invoiceNo: `MAIN/2627/${String(id).padStart(6, '0')}`, invoiceDate: '2026-12-23', custName: null, custPhone: null,
  items: 1, netPayable: 1000, paymentModes: 'CASH', status: 'POSTED', postedBy: 'Cashier',
});

let token: ReturnType<typeof signal<string | null>>;
let http: HttpTestingController;

beforeEach(() => {
  token = signal<string | null>(CASHIER);
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]),
      { provide: SessionService, useValue: { accessToken: token, can: () => true } },
    ],
  });
  http = TestBed.inject(HttpTestingController);
  vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
});

afterEach(() => vi.restoreAllMocks());

/** Lets the effect send its request (and afterNextRender run) in this zoneless test. */
async function settle(fixture?: { detectChanges(): void; whenStable(): Promise<unknown> }) {
  fixture?.detectChanges();
  await new Promise((r) => setTimeout(r));
  await fixture?.whenStable();
}

/** The requests not answered yet. `match` takes them off the queue: call once per request. */
function pending(): TestRequest[] {
  return http.match(URL).filter((r) => !r.cancelled);
}

function answer(call: TestRequest, rows: PostedBillRow[], total = rows.length) {
  call.flush({
    success: true, traceId: 'T', timestamp: '', messages: [],
    data: { rows, sums: { bills: total, netPayable: 1000 * total, received: [{ mode: 'CASH', amount: 1000 * total }] },
      from: '2026-12-23', to: '2026-12-23', allDates: false },
    pagination: { totalCount: total, pageIndex: 0, pageSize: 50 },
  });
}

async function open() {
  const fixture = TestBed.createComponent(PostedBills);
  await settle(fixture);
  return fixture;
}

describe('PostedBills', () => {
  it('Alt+C clears every filter, searches today from page 1 and puts the cursor in the bill number', async () => {
    const fixture = await open();
    const list = fixture.componentInstance;
    answer(pending()[0], [bill(1)]);
    await settle(fixture);
    list.form().set({ number: '123', customer: 'Ravi', from: '2026-11-01' });
    list.search();
    list.query.update((q) => ({ ...q, page: { index: 2, size: 50 } }));
    await settle(fixture);
    for (const call of pending()) answer(call, []);
    await settle(fixture);

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'c', code: 'KeyC', altKey: true, bubbles: true, cancelable: true }));
    await settle(fixture);
    const sent = pending();
    expect(sent).toHaveLength(1);
    expect(sent[0].request.body).toEqual({ sort: [], page: { index: 0, size: 50 } });
    expect(Object.values(list.filterValue()).filter((v) => v !== null && v !== undefined && v !== '')).toEqual([]);
    answer(sent[0], [bill(1)]);
    await settle(fixture);
    expect(document.activeElement?.closest('[data-cf-field]')?.getAttribute('data-cf-field')).toBe('number');
  });

  it('F6 moves the cursor from the filters to the list and back; Shift+F6 too', async () => {
    const fixture = await open();
    answer(pending()[0], [bill(1), bill(2)]);
    await settle(fixture);
    const where = () => document.activeElement?.closest('[data-cf-part]')?.getAttribute('data-cf-part');
    const press = async (shiftKey = false) => {
      document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key: 'F6', code: 'F6', shiftKey, bubbles: true, cancelable: true }));
      await settle(fixture);
    };
    expect(where()).toBe('filters');
    await press();
    expect(where()).toBe('bills');
    expect(document.activeElement?.closest('tr')?.textContent).toContain('MAIN/2627/000001');
    await press();
    expect(where()).toBe('filters');
    await press(true);
    expect(where()).toBe('bills');
    await press(true);
    expect(where()).toBe('filters');
    expect(pending()).toHaveLength(0); // moving the cursor searches nothing
  });

  it('udhaar received stands per mode, never as one total, and with the cash hidden nothing gives it away (D21, D24)', async () => {
    const fixture = await open();
    pending()[0].flush({
      success: true, traceId: 'T', timestamp: '', messages: [],
      data: { rows: [{ ...bill(1), due: 400 }], from: '2026-12-23', to: '2026-12-23', allDates: false,
        sums: { bills: 1, netPayable: null, voided: 0, received: [{ mode: 'UPI', amount: 2000 }], refunded: [], cashHidden: true, onUdhaar: 700,
          receipts: [{ mode: 'UPI', in: 300, out: 50, count: 2 }], drawer: [{ mode: 'UPI', amount: 2250 }] } },
      pagination: { totalCount: 1, pageIndex: 0, pageSize: 50 },
    });
    await settle(fixture);
    const root = fixture.nativeElement as HTMLElement;
    const text = (name: string) => root.querySelector(`[data-cf-field="${name}"]`)?.textContent?.replace(/\s+/g, ' ');
    expect(text('sum.onUdhaar')).toContain('₹700.00');
    expect(text('receipt.UPI')).toContain('₹300.00');
    expect(text('receipt.CASH')).toBeUndefined();
    expect(root.querySelector('[data-cf-field="sum.receipts"]')!.querySelectorAll('.bills-sum')).toHaveLength(1);
    expect(text('drawer.UPI')).toContain('₹2,250.00'); // shown for receipts alone, without a refund
    expect(text('sum.cashHidden')).toBeDefined();
    expect(root.querySelector('[data-cf-part="bills"]')?.textContent).toContain('400.00');
  });

  it('back from a bill on page 2: same filters, page, size and sort, and the cursor on that bill', async () => {
    const focus = vi.spyOn(CfGrid.prototype, 'focusCell');
    const first = await open();
    const list = first.componentInstance;
    answer(pending()[0], [bill(1)], 120);
    await settle(first);

    list.applied.set({ customer: 'Ravi', from: null, to: null });
    list.query.set({ sort: [{ field: 'netPayable', dir: 'desc' }], filters: {}, match: 'all', page: { index: 1, size: 100 } });
    await settle(first);
    const sent = pending()[0];
    expect(sent.request.body).toMatchObject({ customer: 'Ravi', page: { index: 1, size: 100 }, sort: [{ field: 'netPayable', dir: 'desc' }] });
    answer(sent, [bill(141), bill(142)], 120);
    await settle(first);

    list.open({ id: 142 });
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledWith(['/sales/bill', 142]);
    first.destroy();

    const back = await open();
    const again = pending()[0];
    expect(again.request.body).toEqual(sent.request.body);
    expect(back.componentInstance.filterInitial()).toEqual({ customer: 'Ravi', from: null, to: null });
    answer(again, [bill(141), bill(142)], 120);
    await settle(back);
    expect(focus).toHaveBeenCalledWith(142, 'invoiceNo');
  });

  it('back when that bill is no longer on the page: nothing selected, no error', async () => {
    const focus = vi.spyOn(CfGrid.prototype, 'focusCell');
    const first = await open();
    answer(pending()[0], [bill(7)]);
    await settle(first);
    first.componentInstance.open({ id: 7 });
    first.destroy();

    const back = await open();
    answer(pending()[0], [bill(8)]);
    await settle(back);
    expect(focus).not.toHaveBeenCalled();
    expect(back.componentInstance.error()).toBeNull();
    expect(back.componentInstance.rows().map((r) => r['id'])).toEqual([8]);
  });

  it('an untouched date stays "today": sent and kept as null, never as a fixed day', async () => {
    const first = await open();
    const call = pending()[0];
    expect(call.request.body).toMatchObject({ page: { index: 0, size: 50 } });
    expect((call.request.body as Record<string, unknown>)['from'] ?? null).toBeNull();
    answer(call, [bill(1)]);
    await settle(first);
    first.componentInstance.search(); // Search with the form untouched
    await settle(first);
    answer(pending()[0], [bill(1)]);
    first.destroy();

    const back = await open();
    const call2 = pending()[0];
    const body = call2.request.body as Record<string, unknown>;
    expect(body['from'] ?? null).toBeNull();
    expect(body['to'] ?? null).toBeNull();
    // The day shown comes from the server's answer, not from the saved state.
    answer(call2, []);
    await settle(back);
    expect(back.componentInstance.range()).toBe('23/12/2026');
  });

  it('an older answer never replaces a newer one', async () => {
    const fixture = await open();
    const list = fixture.componentInstance;
    answer(pending()[0], []);
    await settle(fixture);
    list.applied.set({ customer: 'A' });
    await settle(fixture);
    list.applied.set({ customer: 'B' });
    await settle(fixture);
    const [older, newer] = pending();
    answer(newer, [bill(2)]);
    await settle(fixture);
    answer(older, [bill(1)]);
    await settle(fixture);
    expect(list.rows().map((r) => r['id'])).toEqual([2]);
  });

  it('a refused bill number shows under its field, not in the banner', async () => {
    const fixture = await open();
    pending()[0].flush({ success: false, data: null, traceId: 'T', timestamp: '', messages: [
      { code: 'INVOICE_NUMBER_TOO_LONG', field: 'number', text: 'At most 6 digits', severity: 'ERROR', displayType: 'INLINE' },
    ] }, { status: 422, statusText: 'Refused' });
    await settle(fixture);
    expect(fixture.componentInstance.filterMessages()).toMatchObject([{ field: 'number', text: 'At most 6 digits' }]);
    expect(fixture.componentInstance.error()).toBeNull();
  });
});

describe('PostedBillsState', () => {
  const snapshot = { filters: { number: '12' }, query: { sort: [], filters: {}, match: 'all' as const, page: { index: 1, size: 50 } }, openedId: 5 };

  it.each([
    ['sign-out or an expired session', null],
    ['another user', jwt({ cid: '1', uid: 'owner', bid: '1' })],
    ['another client', jwt({ cid: '2', uid: 'cashier', bid: '1' })],
    ['another branch', jwt({ cid: '1', uid: 'cashier', bid: '2' })],
  ])('is dropped on %s', (_, next) => {
    const state = TestBed.inject(PostedBillsState);
    state.save(snapshot);
    token.set(next);
    TestBed.tick(); // runs the effect
    token.set(CASHIER); // even back to the same person, nothing comes back
    TestBed.tick();
    expect(state.restore()).toBeNull();
  });

  it('is dropped by restore() too, before the effect has run', () => {
    const state = TestBed.inject(PostedBillsState);
    state.save(snapshot);
    token.set(jwt({ cid: '1', uid: 'cashier', bid: '2' }));
    expect(state.restore()).toBeNull();
  });

  it('survives a renewed token for the same client, user and branch', () => {
    const state = TestBed.inject(PostedBillsState);
    state.save(snapshot);
    token.set(jwt({ cid: '1', uid: 'cashier', bid: '1', exp: 999 }));
    TestBed.tick();
    expect(state.restore()).toEqual(snapshot);
  });

  it('saves nothing while signed out', () => {
    const state = TestBed.inject(PostedBillsState);
    token.set(null);
    state.save(snapshot);
    token.set(CASHIER);
    expect(state.restore()).toBeNull();
  });
});

describe('PostedBills: cash hidden (D21)', () => {
  it('without the cash, net payable is not shown either: the note stands in its place', async () => {
    const fixture = await open();
    pending()[0].flush({
      success: true, traceId: 'T', timestamp: '', messages: [],
      data: {
        rows: [bill(1)],
        sums: { bills: 1, netPayable: null, voided: 0, received: [{ mode: 'UPI', amount: 2000 }], refunded: [], drawer: [{ mode: 'UPI', amount: 2000 }],
          cashHidden: true },
        from: '2026-12-23', to: '2026-12-23', allDates: false,
      },
      pagination: { totalCount: 1, pageIndex: 0, pageSize: 50 },
    });
    await settle(fixture);
    const root = fixture.nativeElement as HTMLElement;
    const net = root.querySelector('[data-cf-field="sum.netPayable"]')!.textContent!;
    expect(net).toContain('BILLS_NET_HIDDEN');
    expect(net).not.toContain('₹');
    expect(root.querySelector('[data-cf-field="sum.cashHidden"]')).not.toBeNull();
    expect(root.querySelector('[data-cf-field="sum.CASH"]')).toBeNull();
  });
});

describe('PostedBills: voids', () => {
  it('the strip shows given back and in the drawer per mode; "Voided" lists the bills voided on those days', async () => {
    const fixture = await open();
    const list = fixture.componentInstance;
    answer(pending()[0], []);
    await settle(fixture);
    const voided: PostedBillRow = {
      ...bill(7), status: 'VOID', voidedAt: '2026-12-23T06:30:00Z', voidedBy: 'Cashier', voidReason: 'Wrong customer',
      copiesBeforeVoid: 2, voidedByPoster: true,
    };
    list.applied.set({ customer: 'Ravi' });
    await settle(fixture);
    pending()[0].flush({
      success: true, traceId: 'T', timestamp: '', messages: [],
      data: {
        rows: [voided, bill(8)],
        sums: { bills: 1, netPayable: 1000, voided: 1, received: [{ mode: 'CASH', amount: 2000 }],
          refunded: [{ mode: 'CASH', amount: 1000 }], drawer: [{ mode: 'CASH', amount: 1000 }] },
        from: '2026-12-23', to: '2026-12-23', allDates: false,
      },
      pagination: { totalCount: 2, pageIndex: 0, pageSize: 50 },
    });
    await settle(fixture);
    for (const call of pending()) answer(call, []);
    const root = fixture.nativeElement as HTMLElement;
    const text = (field: string) => root.querySelector(`[data-cf-field="${field}"]`)?.textContent?.replace(/\s+/g, ' ').trim();
    expect(text('sum.voided')).toBe('BILLS_VOIDED1');
    expect(text('refund.CASH')).toBe('PAY_MODE_CASH₹1,000.00');
    expect(text('drawer.CASH')).toBe('PAY_MODE_CASH₹1,000.00');
    // The owner's two signals, as words in the row.
    expect(list.rows()[0]['voidNote']).toBe('BILLS_VOID_AFTER_COPIES · BILLS_VOID_BY_POSTER');
    expect(list.rows()[1]['voidNote']).toBe('');

    root.querySelector<HTMLButtonElement>('[data-cf-action="showVoided"]')!.click();
    await settle(fixture);
    const sent = pending();
    expect(sent).toHaveLength(1);
    expect(sent[0].request.body).toMatchObject({ customer: 'Ravi', status: 'VOID', page: { index: 0 } });
    expect(list.filterValue()['status']).toBe('VOID');
    answer(sent[0], []);
  });

  it('no refund that day: no given-back or drawer lines', async () => {
    const fixture = await open();
    answer(pending()[0], [bill(1)]);
    await settle(fixture);
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('[data-cf-field="sum.refunded"]')).toBeNull();
    expect(root.querySelector('[data-cf-field="sum.drawer"]')).toBeNull();
  });
});
