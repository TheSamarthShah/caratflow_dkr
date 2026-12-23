import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../../cf-ui.providers';
import { ApiMessage } from '../../../../core/models/api.model';
import { MessageService } from '../../../../core/services/message.service';
import { InvoiceDto } from '../bill-model';
import { VoidPanel } from './void-panel';

/** A posted bill of 1,000: CASH 600 + UPI 400 (with the customer's UTR), and optionally old gold. */
function bill(over: Partial<InvoiceDto> = {}, oldGoldTotal = 0): InvoiceDto {
  return {
    id: 42, rowVersion: 2, status: 'POSTED', invoiceNo: 'MAIN/2627/000123', invoiceDate: '2026-12-21', partyId: null,
    custName: null, custPhone: null, custAddress: null, custStateCode: '24', custGstin: null,
    totals: {
      isInterState: false, taxRuleVersion: 'v1', taxableTotal: 1000, cgstTotal: 0, sgstTotal: 0, igstTotal: 0, invoiceTotal: 1000,
      oldGoldTotal, roundOff: 0, netPayable: 1000 - oldGoldTotal, paidTotal: 1000 - oldGoldTotal,
    },
    lines: [], oldGold: [],
    payments: [{ mode: 'CASH', amount: 600, reference: null }, { mode: 'UPI', amount: 400, reference: 'CUSTOMER-UTR' }],
    rateNotToday: false, ...over,
  };
}

beforeEach(() => {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideCfUi()] });
});

async function render(b: InvoiceDto, today = '2026-12-23', messages: readonly ApiMessage[] = []) {
  const fixture = TestBed.createComponent(VoidPanel);
  fixture.componentRef.setInput('bill', b);
  fixture.componentRef.setInput('today', today);
  fixture.componentRef.setInput('messages', messages);
  fixture.componentRef.setInput('confirmKey', 'F4');
  const settle = async () => {
    for (let i = 0; i < 3; i++) {
      await new Promise((r) => setTimeout(r));
      await fixture.whenStable();
    }
  };
  await settle();
  const panel = fixture.componentInstance;
  const grid = () => fixture.debugElement.query(By.directive(CfGrid)).componentInstance as CfGrid;
  const form = () => fixture.debugElement.query(By.directive(CfForm)).componentInstance as CfForm;
  const field = (name: string) => (fixture.nativeElement as HTMLElement).querySelector(`[data-cf-field="${name}"]`)?.textContent?.trim();
  return { fixture, panel, grid, form, field, settle };
}

describe('VoidPanel', () => {
  it('starts with the payments as refunds: same mode and amount, an EMPTY reference (the refund has its own)', async () => {
    const { grid } = await render(bill());
    expect(grid().rows().map((r) => [r['mode'], r['amount'], r['reference']])).toEqual([['CASH', 600, null], ['UPI', 400, null]]);
  });

  it('asks for a reason and for the UPI refund\'s own reference before it gives anything to send', async () => {
    const { panel, grid, form, settle } = await render(bill());
    expect(panel.request()).toBeNull(); // no reason
    form().set({ reason: '  Wrong customer ' });
    await settle();
    expect(panel.request()).toBeNull(); // the UPI refund has no reference yet
    const upi = grid().keyOf(grid().rows()[1])!;
    grid().setCell(upi, 'reference', 'REFUND-UTR');
    await settle();
    expect(panel.request()).toEqual({
      reason: 'Wrong customer',
      refunds: [{ mode: 'CASH', amount: 600, reference: null }, { mode: 'UPI', amount: 400, reference: 'REFUND-UTR' }],
      oldGoldReturned: false,
    });
  });

  it('a refund without its reference: the cursor goes to THAT cell and the panel says what is wrong, as text', async () => {
    const resolve = vi.spyOn(TestBed.inject(MessageService), 'resolve');
    const { fixture, panel, grid, form, settle } = await render(bill());
    form().set({ reason: 'Wrong customer' });
    await settle();
    expect(panel.request()).toBeNull();
    await settle();

    // Row 2 (UPI), not row 1's first cell, which is fine.
    const active = document.activeElement as HTMLElement;
    expect(active.getAttribute('data-cf-field')).toBe('reference');
    expect(active.getAttribute('data-cf-row')).toBe(String(grid().keyOf(grid().rows()[1])));
    const lines = (fixture.nativeElement as HTMLElement).querySelectorAll('[data-cf-field="voidRefundError"]');
    expect(lines).toHaveLength(1);
    expect(resolve).toHaveBeenCalledWith('VOID_REFUND_ROW_ERROR', expect.objectContaining({ row: 2 }));
  });

  it('warns, without blocking, about an earlier month (GST may be filed) and more cash back than was paid in cash', async () => {
    const { field, grid, settle } = await render(bill({ invoiceDate: '2026-11-30' }));
    expect(field('voidWarnings')).toContain('VOID_WARN_EARLIER_MONTH');
    expect(field('voidWarnings')).not.toContain('VOID_WARN_MORE_CASH');

    const upi = grid().keyOf(grid().rows()[1])!;
    grid().setCell(upi, 'mode', 'CASH'); // the UPI money given back in cash: 1,000 cash out, 600 came in
    await settle();
    expect(field('voidWarnings')).toContain('VOID_WARN_MORE_CASH');
  });

  it('no warning for a bill of this month paid back as it came', async () => {
    const { field } = await render(bill({ invoiceDate: '2026-12-01' }));
    expect(field('voidWarnings')).toBeUndefined();
  });

  it('a bill that took old gold asks for the confirmation; one paid only with old gold has no refund rows', async () => {
    const { panel, form, grid, field, settle } = await render(bill({ payments: [] }, 1000));
    expect(grid().rows()).toEqual([]);
    expect(field('voidNoRefund')).toBe('VOID_NO_REFUND');
    expect(field('voidOldGold')).toContain('VOID_OLD_GOLD_HINT');
    form().set({ reason: 'Gold', oldGoldReturned: true });
    await settle();
    expect(panel.request()).toEqual({ reason: 'Gold', refunds: [], oldGoldReturned: true });
  });

  it('puts each server message at its place: refunds[1].reference at that cell, the reason at the reason, the rest listed', async () => {
    const messages: ApiMessage[] = [
      { code: 'X', text: 'Bad reference', field: 'refunds[1].reference', severity: 'ERROR', displayType: 'INLINE' },
      { code: 'VOID_REFUND_MISMATCH', text: 'Must equal what was paid', field: 'refunds', severity: 'ERROR', displayType: 'INLINE' },
    ];
    const { fixture, panel, grid, form, field, settle } = await render(bill());
    form().set({ reason: 'Typo' });
    grid().setCell(grid().keyOf(grid().rows()[1])!, 'reference', 'R');
    await settle();
    panel.request(); // remembers which row was sent as refunds[1]
    fixture.componentRef.setInput('messages', messages);
    await settle();
    expect([...panel.refundErrors().values()].map((m) => m.text)).toEqual(['Bad reference']);
    expect(field('voidMessages')).toContain('Must equal what was paid');
  });
});
