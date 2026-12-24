import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { MessageService } from '../../../core/services/message.service';
import { BillPrintService } from '../bill-print/bill-print.service';
import { InvoicePrint } from '../bill-print/print-model';
import { SalesApi } from '../sales-api';
import { EstimatePage } from './estimate';
import { EstimateDto } from './estimate-model';

const ESTIMATE: EstimateDto = {
  id: 7, estimateNo: 'MAIN/E2627/000007', estimateDate: '2026-12-23', validUntil: '2026-12-25', status: 'PART_SOLD', pieces: 2, piecesSold: 1,
  seller: { name: 'Shree', legalName: null, address: '1 MG Road', phone: null }, partyId: null, custName: 'Ravi', custPhone: null,
  custAddress: null, custStateCode: '24', lines: [], oldGold: [], createdAt: '2026-12-23T10:00:00Z', createdBy: 'Cashier', panNeededAbove: 200000,
  totals: { isInterState: false, taxableTotal: 1000, cgstTotal: 15, sgstTotal: 15, igstTotal: 0, invoiceTotal: 1030, oldGoldTotal: 0, roundOff: 0, netPayable: 1030 },
  bills: [{ id: 3, status: 'POSTED', invoiceNo: 'MAIN/2627/000002', invoiceDate: '2026-12-24', oldGoldTotal: 0 }],
};
const api = { estimate: vi.fn(), estimatePrint: vi.fn() };
const printer = { size: () => 'A4', setSize: vi.fn(), load: vi.fn(async () => undefined), print: vi.fn<(data: InvoicePrint, size: string) => Promise<void>>() };
let canBill: boolean;

beforeEach(() => {
  canBill = true;
  api.estimate.mockReset().mockResolvedValue(ESTIMATE);
  api.estimatePrint.mockReset().mockResolvedValue({ estimate: ESTIMATE, taxSummary: [], sums: {} });
  printer.print.mockReset().mockResolvedValue(undefined);
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]),
      { provide: SalesApi, useValue: api }, { provide: BillPrintService, useValue: printer },
      { provide: SessionService, useValue: { can: (p: string) => p !== Permission.salesBill || canBill } },
    ],
  });
});

async function render() {
  const fixture = TestBed.createComponent(EstimatePage);
  fixture.componentRef.setInput('id', '7');
  const settle = async () => { for (let i = 0; i < 3; i++) { await new Promise((r) => setTimeout(r)); await fixture.whenStable(); } };
  await settle();
  const root = fixture.nativeElement as HTMLElement;
  const press = async (key: string, init: KeyboardEventInit) => {
    const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init });
    document.dispatchEvent(event);
    await settle();
    return event;
  };
  return { at: (s: string) => root.querySelector<HTMLElement>(s), press };
}

describe('EstimatePage', () => {
  it('shows the stored estimate, its status and bills, and that the bill will need a PAN', async () => {
    const { at } = await render();
    expect(at('[data-cf-field="estimateNo"]')!.textContent).toBe('MAIN/E2627/000007');
    expect(at('[data-cf-field="status"]')!.textContent).toBe('ESTIMATE_STATUS_PART_SOLD');
    expect(at('[data-cf-field="validUntil"]')!.textContent).toBe('25/12/2026');
    expect(at('[data-cf-field="netPayable"]')!.textContent).toBe('₹ 1,030.00');
    expect(at('[data-cf-field="bills"]')!.textContent).toContain('MAIN/2627/000002');
    expect(at('[data-cf-field="panNeeded"]')).not.toBeNull();
    expect(at('[data-cf-field="paidNotSaved"]')).toBeNull();
  });

  it('Ctrl+P prints it as an estimate, without the PAN hint or a payment', async () => {
    const { press } = await render();
    expect((await press('p', { ctrlKey: true })).defaultPrevented).toBe(true);
    const [data, size] = printer.print.mock.calls[0];
    expect(size).toBe('A4');
    expect(data.estimate).toEqual({ no: 'MAIN/E2627/000007', validUntil: '2026-12-25' });
    expect(data.bill.payments).toEqual([]);
    expect(data.bill.invoiceNo).toBeNull();
    expect(JSON.stringify(data)).not.toMatch(/pan/i);
  });

  it('without sales.bill: to look at only; Ctrl+P says why', async () => {
    canBill = false;
    const say = vi.spyOn(TestBed.inject(MessageService), 'showCode').mockImplementation(() => undefined);
    const { at, press } = await render();
    for (const action of ['toBill', 'print', 'nextBill']) expect(at(`[data-cf-action="${action}"]`)).toBeNull();
    await press('p', { ctrlKey: true });
    expect(say).toHaveBeenCalledWith('ESTIMATE_PRINT_NOT_ALLOWED');
    expect(printer.print).not.toHaveBeenCalled();
  });

  it('no answer: says so, and Alt+R asks again', async () => {
    api.estimate.mockRejectedValueOnce({ success: false, data: null, traceId: '', timestamp: '', status: 0, messages: [] });
    const { at, press } = await render();
    expect(at('[data-cf-field="loadError"]')!.textContent).toContain('BILL_NO_ANSWER');
    await press('r', { altKey: true });
    expect(at('[data-cf-field="estimateNo"]')).not.toBeNull();
  });
});
