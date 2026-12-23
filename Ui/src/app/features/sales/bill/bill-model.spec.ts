import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Subject } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { failureOf } from '../sales-api';
import {
  billContent, InvoiceDto, InvoiceResponse, isWhatWeSent, PriceInput, priceInput, routeBillMessages, samePrice,
} from './bill-model';
import { BillPricer } from './bill-pricer';
import { ScanQueue, ScanResult } from './scan-queue';

const LINE = { tagId: 1, tagRowVersion: 1, discountAmount: null };
const bill = (over: Partial<InvoiceDto> = {}): InvoiceDto => ({
  id: 1, rowVersion: 1, status: 'DRAFT', invoiceNo: null, invoiceDate: '2026-12-21', partyId: null, custName: null, custPhone: null,
  custAddress: null, custStateCode: '24', custGstin: null, rateNotToday: false, oldGold: [], payments: [],
  totals: {
    isInterState: false, taxRuleVersion: 'v1', taxableTotal: 1000, cgstTotal: 15, sgstTotal: 15, igstTotal: 0, invoiceTotal: 1030,
    oldGoldTotal: 0, roundOff: 0, netPayable: 1030, paidTotal: 0,
  },
  lines: [{ tagId: 1, tagNo: 'R1', netWt: 5, ratePerGram: 200, makingAmount: 0, lineTotal: 1030, hsnCode: '7113' }],
  ...over,
});

describe('what is priced: "complete row" is less than what Hold and Post need', () => {
  const keys = { lines: [1], oldGold: [1, 2], payments: [1, 2, 3] };

  it('counts a payment without its reference and old gold without its description, but no half-typed row', () => {
    const gold = [
      { description: 'chain', metalType: 'GOLD', grossWt: 5, touchPercent: null },
      { metalType: 'GOLD', grossWt: 10, lessWt: 0, touchPercent: 90 },
    ];
    const pay = [{ mode: 'CASH' }, { mode: 'UPI', amount: 500 }, { mode: 'CARD', amount: 100, reference: 'x' }];
    const input = priceInput(billContent({}, [LINE], gold, pay), keys, [LINE], gold)!;

    expect(input.body.oldGold).toHaveLength(1);
    expect(input.body.payments.map((p) => p.amount)).toEqual([500, 100]);
    // The row keys follow the rows that were sent, so oldGold[0] of an answer finds the right row.
    expect(input.index).toEqual({ lines: [1], oldGold: [2], payments: [2, 3] });
  });

  it('gives the same request while a reference or description is typed: no new price is asked for', () => {
    const at = (reference: string, description: string) => {
      const gold = [{ description, metalType: 'GOLD', grossWt: 10, touchPercent: 90 }];
      return priceInput(billContent({}, [LINE], gold, [{ mode: 'UPI', amount: 5, reference }]), keys, [LINE], gold);
    };
    expect(at('', '')).toEqual(at('UPI123', 'old chain'));
  });

  it('prices nothing for an empty bill or while a number cell holds text', () => {
    expect(priceInput(billContent({}, [], [], []), keys, [], [])).toBeNull();
    const typed = { ...LINE, discountAmount: '12x' };
    expect(priceInput(billContent({}, [typed], [], []), keys, [typed], [])).toBeNull();
  });
});

describe('comparing two bills', () => {
  it('compares every line and total, not only net payable', () => {
    expect(samePrice(bill(), bill())).toBe(true);
    expect(samePrice(bill(), bill({ rowVersion: 9, lines: [{ ...bill().lines[0], hsnCode: '7114' }] }))).toBe(true);
    // Same net payable: only a line, only the split of the tax, only the round-off.
    expect(samePrice(bill(), bill({ lines: [{ ...bill().lines[0], makingAmount: 1 }] }))).toBe(false);
    expect(samePrice(bill(), bill({ totals: { ...bill().totals, isInterState: true, cgstTotal: 0, sgstTotal: 0, igstTotal: 30 } }))).toBe(false);
    expect(samePrice(bill(), bill({ totals: { ...bill().totals, roundOff: 0.4 } }))).toBe(false);
    expect(samePrice(bill(), bill({ lines: [] }))).toBe(false);
  });

  it('ignores the names a line shows, like the server since migration 113: a renamed category is not a new price', () => {
    const named = (itemName: string, purityName: string, huids: string) =>
      bill({ lines: [{ ...bill().lines[0], itemName, purityName, huids }] });
    expect(samePrice(named('Ring', '22K', 'ABC123'), named('Finger ring', '22 carat', 'ABC123, DEF456'))).toBe(true);
  });

  it('recognises our own save by its content', () => {
    const sent = billContent({ custName: 'Asha', custPhone: '98765 43210' }, [LINE], [], []);
    const stored = { ...sent, custPhone: '9876543210', custStateCode: '24' }; // cleaned and filled in by the server
    expect(isWhatWeSent(sent, stored)).toBe(true);
    expect(isWhatWeSent(sent, { ...stored, lines: [{ ...stored.lines[0], discountAmount: 5 }] })).toBe(false);
    expect(isWhatWeSent({ ...sent, custStateCode: '27' }, stored)).toBe(false);
  });
});

it('sends each server message to its row by the order of the request', () => {
  const index = { lines: [11, 22, 33], oldGold: [], payments: [1] };
  const message = (code: string, field?: string, params?: Record<string, unknown>) =>
    ({ code, field, params, text: code, displayType: 'INLINE', severity: 'ERROR' }) as never;
  const out = routeBillMessages([
    message('X', 'lines[2].discountAmount'), message('TAG_CHANGED_SINCE_SCAN', 'lines[0].tagRowVersion'),
    message('TAG_NOT_AVAILABLE', undefined, { tagNo: 'R22' }), message('P', 'custPhone'), message('BILL_NOT_FULLY_PAID', 'payments'),
  ], index, (tag) => (tag === 'R22' ? 22 : undefined));

  expect(out.lines.size).toBe(3);
  expect(out.changed).toEqual([11]);
  expect(out.unavailable).toEqual([22]);
  expect(out.customer.map((m) => m.field)).toEqual(['custPhone']);
  expect(out.screen.map((m) => m.code)).toEqual(['BILL_NOT_FULLY_PAID']);
});

it('treats any 5xx as unknown, also one with our own error envelope', () => {
  const envelope = (status: number) => ({ success: false, data: null, messages: [{ code: 'X' }], traceId: 't', timestamp: '', status });
  expect(failureOf(envelope(500)).unknown).toBe(true);
  expect(failureOf(envelope(409)).unknown).toBe(false);
  expect(failureOf(new Error('offline')).unknown).toBe(true);
});

it('BillPricer ignores an old answer, and is pending from the very change on', () => {
  const amount = signal(1);
  const calls: Subject<InvoiceResponse>[] = [];
  const priced: number[] = [];
  const pricer = TestBed.runInInjectionContext(() => new BillPricer({
    input: () => ({ body: { amount: amount() }, index: {} }) as unknown as PriceInput,
    calculate: () => {
      const call = new Subject<InvoiceResponse>();
      calls.push(call);
      return call;
    },
    onPriced: (r) => priced.push(r.bill.totals.netPayable),
    onFailed: vi.fn(),
  }));
  const answer = (net: number) => ({ bill: bill({ totals: { ...bill().totals, netPayable: net } }), stateAssumed: false, warnings: [] });
  TestBed.tick();
  pricer.now();
  amount.set(2);
  expect(pricer.pending()).toBe(true); // before any effect ran

  // An answer that slips in before the old request is cancelled must not count either.
  calls[0].next(answer(1));
  expect(priced).toEqual([]);
  TestBed.tick();
  pricer.now();
  calls[1].next(answer(2));
  calls[0].next(answer(1));

  expect(priced).toEqual([2]);
  expect(pricer.fresh()).toBe(true);
});

it('ScanQueue handles scans one by one in order and keeps an unanswered one', async () => {
  const seen: string[] = [];
  let next: ScanResult = 'added';
  const queue = new ScanQueue(async (tag) => {
    seen.push(tag);
    await Promise.resolve();
    return next;
  });
  expect(await Promise.all([queue.push('A'), queue.push('B')])).toEqual(['added', 'added']);
  expect(seen).toEqual(['A', 'B']);

  next = 'keep';
  expect(await queue.push('C')).toBe('keep');
  expect(queue.waiting()).toEqual(['C']);
  expect(queue.stopped()).toBe(true);
  next = 'added';
  expect(await queue.push('D')).toBe('added');
  expect(seen).toEqual(['A', 'B', 'C', 'C', 'D']);
  expect(queue.busy()).toBe(false);
});

it('ScanQueue answers every push: a tag behind one without an answer gets "keep", a cleared one "cleared"', async () => {
  let next: ScanResult = 'keep';
  const queue = new ScanQueue(async () => {
    await Promise.resolve();
    return next;
  });
  const [c, d] = await Promise.all([queue.push('C'), queue.push('D')]); // D waits behind C: it must not hang
  expect([c, d]).toEqual(['keep', 'keep']);
  expect(queue.waiting()).toEqual(['C', 'D']);

  const never = new ScanQueue(() => new Promise<ScanResult>(() => undefined));
  const e = never.push('E');
  never.clear();
  expect(await e).toBe('cleared');
  next = 'refused';
  await queue.retry();
  expect(queue.busy()).toBe(false);
});
