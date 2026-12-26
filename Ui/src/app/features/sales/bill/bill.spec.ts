import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { provideRouter, Router, TitleStrategy, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { CfConfirm } from '@cf/ui/templates';
import { Observable, of, throwError } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { Permission, PermissionName } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { MessageService } from '../../../core/services/message.service';
import { PageTitle } from '../../../core/services/page-title';
import { BillPrintService } from '../bill-print/bill-print.service';
import { InvoicePrint } from '../bill-print/print-model';
import { SalesApi } from '../sales-api';
import { AccountBrief, UdhaarApi } from '../../udhaar/udhaar-api';
import { SALES_ROUTES } from '../sales.routes';
import { EstimateDto, EstimateForBill, EstimateRequest } from '../estimate/estimate-model';
import { EstimatePage } from '../estimate/estimate';
import { Bill } from './bill';
import { BillOnAccount, InvoiceDto, InvoiceRequest, InvoiceResponse, Row, ScannedTag, VoidRequest } from './bill-model';

/** The browser's own crypto, kept before a test replaces the global one. */
const realCrypto = globalThis.crypto;

/** Somewhere else to go: leaving the bill. */
@Component({ template: '' })
class Elsewhere {}

/** A tiny server: every piece costs `price[tagId]` with GST, old gold pays 100 per gram. */
const price: Record<number, number> = {};
const tags: Record<string, ScannedTag> = {};
let stored: InvoiceDto | null;
let warnings: Row[];
let version: number;
/** The fake server's save keys: key → the id of the bill it holds. */
let keys: Map<string, number>;

function priced(body: InvoiceRequest, over: Partial<InvoiceDto> = {}): InvoiceDto {
  const lines = body.lines.map((l) => ({
    ...l, tagNo: `R${l.tagId}`, purityCode: '22K', grossWt: 5, stoneWt: 0, netWt: 5, ratePerGram: 100, makingAmount: 0, stoneAmount: 0,
    lineTotal: price[l.tagId] - l.discountAmount,
  }));
  const oldGold = body.oldGold.map((o) => ({ ...o, netWt: o.grossWt, fineWt: o.grossWt, ratePerGram: 100, amount: (o.grossWt ?? 0) * 100 }));
  const invoiceTotal = lines.reduce((sum, l) => sum + l.lineTotal, 0);
  const oldGoldTotal = oldGold.reduce((sum, o) => sum + o.amount, 0);
  return {
    id: body.id, rowVersion: body.rowVersion, status: 'DRAFT', invoiceNo: null, invoiceDate: '2026-12-21', partyId: body.partyId,
    custName: body.custName, custPhone: body.custPhone, custAddress: body.custAddress, custStateCode: body.custStateCode ?? '24', custGstin: null,
    totals: {
      isInterState: false, taxRuleVersion: 'v1', taxableTotal: invoiceTotal, cgstTotal: 0, sgstTotal: 0, igstTotal: 0, invoiceTotal,
      oldGoldTotal, roundOff: 0, netPayable: invoiceTotal - oldGoldTotal, paidTotal: body.payments.reduce((sum, p) => sum + (p.amount ?? 0), 0),
    },
    lines, oldGold, payments: body.payments.map((p) => ({ ...p })), rateNotToday: false, restOnUdhaar: body.restOnUdhaar, ...over,
  };
}
const answer = (body: InvoiceRequest): InvoiceResponse => ({ bill: priced(body), stateAssumed: false, warnings: warnings as never });
/** Save, like the server: a new bill whose key is already held gets that bill as stored, and nothing is written. */
const store = (body: InvoiceRequest): InvoiceResponse => {
  const held = body.id === null && body.saveKey ? keys.get(body.saveKey) : undefined;
  if (held !== undefined && stored?.id === held) return { bill: stored, stateAssumed: false, warnings: [], alreadySaved: true };
  stored = priced(body, { id: body.id ?? 42, rowVersion: ++version });
  if (body.id === null && body.saveKey) keys.set(body.saveKey, stored.id!);
  return { ...answer(body), bill: stored };
};
/** A save that arrives (and holds the bill) but whose answer is lost on the way back. */
const arrivesButLost = async (body: InvoiceRequest): Promise<InvoiceResponse> => {
  store(body);
  throw LOST;
};
const SELLER = { name: 'Shree Jewellers', legalName: 'Shree Jewellers Pvt Ltd', address: '1 MG Road', phone: null, stateCode: '24', gstin: '24AAAAA0000A1Z5', bisNo: null };
const posted = () => (stored = { ...stored!, status: 'POSTED', invoiceNo: 'MAIN/2627/000123', seller: SELLER });

const api = {
  calculate: vi.fn<(body: InvoiceRequest) => Observable<InvoiceResponse>>(),
  save: vi.fn<(body: InvoiceRequest) => Promise<InvoiceResponse>>(),
  post: vi.fn<(id: number, rowVersion: number) => Promise<{ bill: InvoiceDto; alreadyPosted: boolean }>>(),
  get: vi.fn<(id: number) => Promise<InvoiceDto>>(),
  tagByNo: vi.fn<(tagNo: string) => Promise<ScannedTag>>(),
  tag: vi.fn<(id: number) => Promise<ScannedTag>>(),
  drafts: vi.fn<() => Promise<{ rows: Row[]; total: number }>>(),
  print: vi.fn<(id: number) => Promise<InvoicePrint>>(),
  void: vi.fn<(id: number, body: VoidRequest) => Promise<{ bill: InvoiceDto; alreadyVoided: boolean }>>(),
  saveEstimate: vi.fn<(body: EstimateRequest) => Promise<{ estimate: EstimateDto; alreadySaved: boolean }>>(),
  estimate: vi.fn<(id: number) => Promise<EstimateDto>>(),
  estimateForBill: vi.fn<(id: number) => Promise<EstimateForBill>>(),
  onAccount: vi.fn<(id: number) => Promise<BillOnAccount | null>>(),
};
const accounts = { brief: vi.fn<(partyId: number) => Promise<AccountBrief>>() };
/** The print page itself is BillPrint's spec; here only what the counter hands it. */
const printer = {
  size: vi.fn(() => 'A4' as const), setSize: vi.fn(), load: vi.fn<() => Promise<void>>(),
  print: vi.fn<(data: InvoicePrint, size: string) => Promise<void>>(),
};

/** A refused call as the interceptor rethrows it. */
const refusal = (status: number, code: string, field?: string, params?: Row) => ({
  success: false, data: null, traceId: 't', timestamp: '', status,
  messages: [{ code, field, params, text: code, displayType: 'DIALOG', severity: 'ERROR' }],
});
const LOST = { success: false, data: null, traceId: 't', timestamp: '', status: 0, messages: [] };

let permissions: Set<PermissionName>;
const ask = vi.fn();
const discardChanges = vi.fn();

beforeEach(() => {
  permissions = new Set<PermissionName>([Permission.salesView, Permission.salesBill]);
  Object.assign(price, { 1: 1000, 2: 2000, 3: 3000 });
  for (const id of [1, 2, 3]) tags[`R${id}`] = { id, tagNo: `R${id}`, status: 'IN_STOCK', rowVersion: 1 };
  stored = null;
  warnings = [];
  version = 0;
  keys = new Map();
  for (const f of [...Object.values(api), accounts.brief, ask, discardChanges, printer.setSize, printer.load, printer.print]) f.mockReset();
  api.print.mockImplementation(async () => ({ copyNo: 1, bill: stored!, taxSummary: [], sums: {} as InvoicePrint['sums'] }));
  printer.load.mockResolvedValue(undefined);
  printer.print.mockResolvedValue(undefined);
  api.calculate.mockImplementation((body) => of(answer(body)));
  api.save.mockImplementation(async (body) => store(body));
  api.post.mockImplementation(async () => ({ bill: posted(), alreadyPosted: false }));
  api.get.mockImplementation(async () => stored!);
  api.tagByNo.mockImplementation(async (no) => tags[no]);
  api.tag.mockImplementation(async (id) => tags[`R${id}`]);
  api.drafts.mockImplementation(async () => ({ rows: [], total: 0 }));
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(),
      provideRouter([{ path: 'sales', children: SALES_ROUTES }, { path: 'elsewhere', title: 'ELSEWHERE', component: Elsewhere }],
        withComponentInputBinding()),
      { provide: SalesApi, useValue: api },
      { provide: UdhaarApi, useValue: accounts },
      { provide: BillPrintService, useValue: printer },
      { provide: CfConfirm, useValue: { ask, discardChanges } },
      { provide: SessionService, useValue: { can: (p: PermissionName) => permissions.has(p) } },
    ],
  });
});

async function render(id: string | number = 'new') {
  const harness = await RouterTestingHarness.create();
  const bill = await harness.navigateByUrl(`/sales/bill/${id}`, Bill);
  bill.retryDelays = [0, 0, 0];
  const root = harness.routeNativeElement!;
  const settle = async () => {
    for (let i = 0; i < 4; i++) {
      await new Promise((r) => setTimeout(r));
      await harness.fixture.whenStable();
    }
  };
  await settle();
  const at = <T extends HTMLElement = HTMLElement>(selector: string) => root.querySelector<T>(selector);
  const field = (name: string) => at(`[data-cf-field="${name}"]`)?.textContent?.trim();
  /** A key where the focus is, exactly like the keyboard. */
  const key = (name: string, init: KeyboardEventInit = {}) =>
    document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key: name, bubbles: true, cancelable: true, ...init }));
  /** A press: down and, unless it is a repeat, up again (the registry holds back a commit while its key is held). */
  const press = async (name: string, init: KeyboardEventInit = {}) => {
    key(name, init);
    if (!init.repeat) document.activeElement!.dispatchEvent(new KeyboardEvent('keyup', { key: name, bubbles: true, cancelable: true }));
    await settle();
  };
  const type = async (value: string) => {
    const box = document.activeElement as HTMLInputElement;
    box.value = value;
    box.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  };
  const scanBox = () => at<HTMLInputElement>('#bill-scan')!;
  /** What a scanner does: the number, then Enter, without waiting for anything. */
  const scanFast = (tagNo: string) => {
    scanBox().focus();
    scanBox().value = tagNo;
    key('Enter');
  };
  const scan = async (tagNo: string) => {
    scanFast(tagNo);
    await settle();
  };
  /** Scan one piece and pay it in cash. */
  const paidBill = async () => {
    await scan('R1');
    await press('F8');
  };
  const post = async () => {
    await press('F9');
    await press('F9');
  };
  return { bill, settle, at, field, key, press, type, scan, scanFast, scanBox, paidBill, post, goTo: (url: string) => harness.navigateByUrl(url).then(settle),
    destroy: () => harness.fixture.destroy(), url: () => TestBed.inject(Router).url };
}

/** An answer the test gives when it wants to. */
const later = <T>() => {
  let resolve!: (value: T) => void;
  let reject!: (error: unknown) => void;
  const promise = new Promise<T>((yes, no) => ((resolve = yes), (reject = no)));
  return { promise, resolve, reject };
};

/** The grid's own key of a line (a scanned line is new, so its key is not the tag id). */
const keyOf = (bill: Bill, tagId: number) => bill.lines().keyOf(bill.lines().rows().find((r) => r['tagId'] === tagId)!)!;
const tagNos = (bill: Bill) => bill.lines().rows().map((r) => r['tagNo']);

describe('scanning', () => {
  it('starts in the scan box, adds the line, prices it at once and keeps the focus', async () => {
    const { bill, scan, scanBox, field } = await render();
    expect(document.activeElement).toBe(scanBox());
    await scan('R1');
    expect(bill.lines().rows()[0]).toMatchObject({ tagId: 1, tagRowVersion: 1, netWt: 5, lineTotal: 1000 });
    expect(field('netPayable')).toBe('₹ 1,000.00');
    expect(scanBox().value).toBe('');
    expect(document.activeElement).toBe(scanBox());
  });

  it('two fast scans give two lines in their order, though the first answer comes last', async () => {
    let first!: (tag: ScannedTag) => void;
    api.tagByNo.mockImplementationOnce(() => new Promise((resolve) => (first = resolve)));
    const { bill, scanFast, settle } = await render();
    scanFast('R2');
    scanFast('R1');
    await settle();
    expect(bill.scans.waiting()).toEqual(['R2', 'R1']);
    expect(bill.canHold()).toBe(false);
    first(tags['R2']);
    await settle();
    expect(tagNos(bill)).toEqual(['R2', 'R1']);
  });

  it('a duplicate scan says so and highlights its line', async () => {
    const { bill, scan, field } = await render();
    await scan('R1');
    await scan('R2');
    await scan('r1');
    expect(tagNos(bill)).toEqual(['R1', 'R2']);
    expect(field('scanMessage')).toBe('BILL_ALREADY_ON_BILL');
    expect(bill.highlight()).toEqual([keyOf(bill, 1)]);
    expect(api.tagByNo).toHaveBeenCalledTimes(2);
  });

  it('adds no line for a sold or unknown tag, and keeps a scan that got no answer', async () => {
    tags['R3'] = { ...tags['R3'], status: 'SOLD' };
    const { bill, scan, press, field } = await render();
    await scan('R3');
    expect(field('scanMessage')).toBe('BILL_TAG_NOT_IN_STOCK');
    api.tagByNo.mockRejectedValueOnce(refusal(404, 'TAG_NOT_FOUND'));
    await scan('R9');
    expect(field('scanMessage')).toBe('R9: TAG_NOT_FOUND');
    expect(tagNos(bill)).toEqual([]);

    api.tagByNo.mockRejectedValueOnce(LOST);
    await scan('R1');
    expect(bill.scans.waiting()).toEqual(['R1']);
    await press('Enter'); // empty box: try the waiting scans again
    expect(tagNos(bill)).toEqual(['R1']);
  });
});

describe('a tag typed in the scan box is never silently ignored', () => {
  /** Types into the scan box like a person: no Enter. */
  const typeTag = async (r: Awaited<ReturnType<typeof render>>, text: string) => {
    r.scanBox().focus();
    r.scanBox().value = text;
    r.scanBox().dispatchEvent(new Event('input', { bubbles: true }));
    await r.settle();
  };
  const customerInput = (r: Awaited<ReturnType<typeof render>>) => r.at<HTMLInputElement>('[data-cf-part="customer"] [data-cf-input]')!;

  it('the hint and an Add button with the Enter hint; the button adds and puts the focus back in the box', async () => {
    const r = await render();
    expect(r.scanBox().placeholder).toBe('BILL_SCAN_HINT');
    const add = r.at<HTMLButtonElement>('[data-cf-action="addTag"]')!;
    expect(add.textContent).toContain('BILL_SCAN_ADD');
    expect(add.querySelector('kbd')?.textContent).toBe('Enter');
    await typeTag(r, 'R1');
    add.focus(); // a real click moves the focus to the button first: that blur must not add as well
    add.click();
    await r.settle();
    expect(tagNos(r.bill)).toEqual(['R1']);
    expect(api.tagByNo).toHaveBeenCalledOnce();
    expect(document.activeElement).toBe(r.scanBox());
    expect(r.scanBox().value).toBe('');
  });

  it('Tab to the next field adds it, and the focus stays where the user went', async () => {
    const r = await render();
    await typeTag(r, 'R1');
    customerInput(r).focus(); // what Tab does: the browser moves the focus, the box blurs
    await r.settle();
    expect(tagNos(r.bill)).toEqual(['R1']);
    expect(document.activeElement).toBe(customerInput(r));
  });

  it('a click on empty space adds it', async () => {
    const r = await render();
    await typeTag(r, ' R1 ');
    r.scanBox().blur();
    await r.settle();
    expect(tagNos(r.bill)).toEqual(['R1']);
  });

  it('Enter + blur sends it once', async () => {
    const r = await render();
    r.scanFast('R1');
    r.scanBox().blur();
    await r.settle();
    expect(api.tagByNo).toHaveBeenCalledOnce();
    expect(tagNos(r.bill)).toEqual(['R1']);
  });

  it('adds nothing when the window lost the focus, for spaces only, or on a typing pause; Esc empties the box', async () => {
    const r = await render();
    const hasFocus = vi.spyOn(document, 'hasFocus').mockReturnValue(false);
    try {
      await typeTag(r, 'R1');
      r.scanBox().blur();
      await r.settle();
    } finally { hasFocus.mockRestore(); }
    expect(api.tagByNo).not.toHaveBeenCalled();
    expect(r.scanBox().value).toBe('R1'); // still there when the cashier comes back

    await typeTag(r, 'R');
    await new Promise((resolve) => setTimeout(resolve, 600)); // a pause in the middle of a number
    await r.settle();
    expect(api.tagByNo).not.toHaveBeenCalled();

    await r.press('Escape');
    expect(r.scanBox().value).toBe('');
    await typeTag(r, '   ');
    r.scanBox().blur();
    await r.settle();
    expect(api.tagByNo).not.toHaveBeenCalled();
    expect(r.scanBox().value).toBe('');
  });

  it('adds nothing while the bill is locked (the post panel is open); the text stays', async () => {
    const r = await render();
    await r.paidBill();
    await r.press('F9'); // the confirm panel
    expect(r.bill.prompt()).not.toBeNull();
    r.scanBox().value = 'R2';
    r.scanBox().dispatchEvent(new Event('input', { bubbles: true }));
    r.scanBox().blur();
    await r.settle();
    expect(api.tagByNo).toHaveBeenCalledOnce(); // only R1
  });

  it('paid bill, R2 typed, F9, F9: R2 is added and priced, the first F9 stops, the second never posts without R2', async () => {
    const r = await render();
    await r.paidBill();
    await typeTag(r, 'R2');
    expect(r.bill.canPost()).toBe(true);
    await r.press('F9');
    expect(tagNos(r.bill)).toEqual(['R1', 'R2']);
    expect(r.bill.notices()).toEqual(['BILL_TAG_ADDED_CHECK']);
    expect(r.bill.prompt()).toBeNull();
    await r.press('F9');
    expect(r.bill.screenMessages()).toEqual(['BILL_STOP_DUE']); // 2000 of R2 still due
    expect(r.bill.prompt()).toBeNull();
    expect(api.post).not.toHaveBeenCalled();
    expect(api.save).not.toHaveBeenCalled();
  });

  it.each([['F9'], ['F10']])('an empty bill, a tag typed, %s: enabled, adds it and stops', async (key) => {
    const r = await render();
    await typeTag(r, 'R1');
    expect(r.bill.canPost()).toBe(true);
    expect(r.bill.canHold()).toBe(true);
    await r.press(key);
    expect(tagNos(r.bill)).toEqual(['R1']);
    expect(r.bill.notices()).toEqual(['BILL_TAG_ADDED_CHECK']);
    expect(api.save).not.toHaveBeenCalled();
    expect(r.bill.prompt()).toBeNull();
  });

  it('F8 on a paid bill with a tag typed: adds it, waits for its price, then fills what is due', async () => {
    const r = await render();
    await r.paidBill();
    await typeTag(r, 'R2');
    expect(r.bill.canFillDue()).toBe(true);
    await r.press('F8');
    expect(tagNos(r.bill)).toEqual(['R1', 'R2']);
    const paid = r.bill.payments().rows().reduce((sum, p) => sum + Number(p['amount'] ?? 0), 0);
    expect(paid).toBe(3000);
    expect(r.bill.notices()).toEqual([]);
  });

  it('a refused tag + F9: says why and stops', async () => {
    const r = await render();
    await r.paidBill();
    api.tagByNo.mockRejectedValueOnce(refusal(404, 'TAG_NOT_FOUND'));
    await typeTag(r, 'R9');
    await r.press('F9');
    expect(r.field('scanMessage')).toBe('R9: TAG_NOT_FOUND');
    expect(r.bill.notices()).toEqual([]);
    expect(r.bill.prompt()).toBeNull();
  });

  it('while one F-key is adding, the other two do nothing', async () => {
    const r = await render();
    let answer!: (tag: ScannedTag) => void;
    api.tagByNo.mockImplementationOnce(() => new Promise((resolve) => (answer = resolve)));
    await typeTag(r, 'R1');
    r.key('F9');
    await new Promise((resolve) => setTimeout(resolve));
    expect(r.bill.canHold()).toBe(false);
    expect(r.bill.canFillDue()).toBe(false);
    r.key('F10');
    r.key('F8');
    answer(tags['R1']);
    await r.settle();
    expect(api.tagByNo).toHaveBeenCalledOnce();
    expect(api.save).not.toHaveBeenCalled();
    expect(r.bill.payments().rows()).toEqual([]);
  });

  it('a mouse click on Post with text in the box: the blur leaves it to Post, which adds it and stops like F9', async () => {
    const r = await render();
    await r.paidBill();
    await typeTag(r, 'R2');
    const post = r.at<HTMLButtonElement>('[data-cf-action="post"]')!;
    expect(post.disabled).toBe(false);
    post.focus(); // the blur on the way to the button
    await r.settle();
    expect(api.tagByNo).toHaveBeenCalledOnce(); // only R1: the blur did not add R2
    post.click();
    await r.settle();
    expect(tagNos(r.bill)).toEqual(['R1', 'R2']);
    expect(r.bill.notices()).toEqual(['BILL_TAG_ADDED_CHECK']);
    expect(r.bill.prompt()).toBeNull();
  });

  it('text in the box, or a scan still in the queue, is unsaved work', async () => {
    const r = await render();
    expect(r.bill.hasUnsavedChanges()).toBe(false);
    await typeTag(r, 'R1');
    expect(r.bill.hasUnsavedChanges()).toBe(true);
    await r.press('Escape');
    expect(r.bill.hasUnsavedChanges()).toBe(false);

    api.tagByNo.mockImplementationOnce(() => new Promise(() => undefined)); // never answers
    await typeTag(r, 'R1');
    r.scanBox().blur(); // e.g. a click on a menu link: the box is empty now, the line not on the bill yet
    await r.settle();
    expect(r.scanBox().value).toBe('');
    expect(r.bill.hasUnsavedChanges()).toBe(true);
  });
});

describe('prices', () => {
  it('disables Post and shows "updating" while a price is on its way', async () => {
    const { bill, paidBill, settle, field, scanFast } = await render();
    await paidBill();
    expect(bill.canPost()).toBe(true);
    let resolve!: () => void;
    api.calculate.mockImplementationOnce((body) => new Observable((o) => {
      resolve = () => { o.next(answer(body)); o.complete(); };
    }));
    scanFast('R2');
    await new Promise((r) => setTimeout(r, 50));
    expect(bill.pricer.pending()).toBe(true);
    expect(bill.canPost()).toBe(false);
    expect(bill.canFillDue()).toBe(false);
    expect(field('updating')).toBe('BILL_UPDATING');
    resolve();
    await settle();
    expect(bill.pricer.fresh()).toBe(true);
    expect(field('due')).toBe('2,000.00');
  });

  it('F8 adds what is due to a row that has an amount, exactly, and is off when nothing is due', async () => {
    const { bill, scan, settle, press } = await render();
    await scan('R1');
    bill.payments().addRow({ mode: 'CARD', amount: 100.1 });
    await settle();
    bill.payments().focusFirst();
    await press('F8');
    expect(bill.payments().rows().map((r) => [r['mode'], r['amount']])).toEqual([['CARD', 1000]]);
    expect(bill.canFillDue()).toBe(false);
  });

  it('too little cash is "short by", never a negative change', async () => {
    const { bill, paidBill, type, at } = await render();
    await paidBill();
    expect(document.activeElement!.closest('.bill-cash')).toBeTruthy(); // F8 went on to cash received
    await type('900');
    expect(bill.change()).toMatchObject({ short: true, text: '100.00' });
    expect(at('[data-cf-field="change"]')!.textContent).toContain('BILL_SHORT_BY');
    await type('1200');
    expect(bill.change()).toMatchObject({ short: false, text: '200.00' });
    expect(bill.payments().rows()[0]['amount']).toBe(1000); // cash received is never the amount sent
  });

  it('a UPI payment counts before its reference is typed, but Hold asks for it', async () => {
    const { bill, scan, settle, press } = await render();
    await scan('R1');
    bill.payments().addRow({ mode: 'UPI', amount: 1000 });
    await settle();
    expect(bill.totals()?.due).toBeNull();
    await press('F10');
    expect(api.save).not.toHaveBeenCalled();
    expect(bill.summaryErrors().map((e) => e.field)).toEqual(['reference']);
  });
});

describe('posting', () => {
  it('F9 asks first, Enter does not confirm, Esc goes back, a second F9 posts', async () => {
    const { bill, paidBill, press, at, field } = await render();
    await paidBill();
    await press('F9');
    expect(at('[data-cf-part="confirmPost"]')).toBeTruthy();
    expect(bill.prompt()).toMatchObject({ net: '1,000.00', customer: 'BILL_WALK_IN', modes: 'PAY_MODE_CASH ₹1,000.00' });
    await press('Enter');
    await press('Enter', { ctrlKey: true });
    expect(api.save).not.toHaveBeenCalled();
    await press('Escape');
    expect(bill.prompt()).toBeNull();
    await press('F9');
    await press('F9');
    expect(api.post).toHaveBeenCalledExactlyOnceWith(42, 1);
    expect(field('invoiceNo')).toBe('MAIN/2627/000123');
    expect(bill.mode()).toBe('Detail');
  });

  it('F9 held where the repeats carry no repeat flag opens the question once and never posts; a fresh press does', async () => {
    const { bill, paidBill, key, press, settle, at } = await render();
    await paidBill();
    key('F9'); // down, held: no key-up
    await settle();
    expect(at('[data-cf-part="confirmPost"]')).toBeTruthy();
    for (let i = 0; i < 5; i++) {
      key('F9'); // a remote desktop's or a USB keyboard's repeat: no flag, no key-up
      await settle();
    }
    expect(api.save).not.toHaveBeenCalled();
    expect(bill.prompt()).not.toBeNull();
    document.activeElement!.dispatchEvent(new KeyboardEvent('keyup', { key: 'F9', bubbles: true }));
    await press('F9');
    expect(api.post).toHaveBeenCalledExactlyOnceWith(42, 1);
  });

  it.each([
    ['still due', 400, 'BILL_STOP_DUE'], ['overpaid', 1500, 'BILL_STOP_OVERPAID'],
  ])('F9 while %s says so at once and goes to the payments: no question, no save', async (_, amount, message) => {
    const { bill, scan, settle, press, scanBox, at, field } = await render();
    await scan('R1');
    bill.payments().addRow({ mode: 'CASH', amount });
    await settle();
    scanBox().focus();
    await press('F9');
    expect(bill.screenMessages()).toEqual([message]);
    expect(at('[data-cf-part="totals"] cf-error-summary')).toBeTruthy();
    expect(field('toCheck')).toBe('BILL_TO_CHECK');
    expect(document.activeElement!.closest('[data-cf-part="payments"]')).toBeTruthy();
    expect(bill.prompt()).toBeNull();
    expect(api.save).not.toHaveBeenCalled();
  });

  it('F9 with old gold worth more than the bill goes to the old gold', async () => {
    const { bill, scan, settle, press } = await render();
    await scan('R1');
    bill.gold().addRow({ description: 'chain', metalType: 'GOLD', grossWt: 20, touchPercent: 90 });
    await settle();
    await press('F9');
    expect(bill.screenMessages()).toEqual(['BILL_STOP_OLD_GOLD']);
    expect(document.activeElement!.closest('[data-cf-part="oldGold"]')).toBeTruthy();
    expect(api.save).not.toHaveBeenCalled();
  });

  it('the confirm panel repeats the warnings', async () => {
    warnings = [{ code: 'CASH_LIMIT_REACHED', text: 'Too much cash', displayType: 'DIALOG', severity: 'ERROR' }];
    const { paidBill, press, field } = await render();
    await paidBill();
    expect(field('promptWarnings')).toBeUndefined();
    await press('F9');
    expect(field('promptWarnings')).toContain('Too much cash');
    expect(field('warnings')).toContain('Too much cash');
  });

  it('the tab title shows the invoice number of the bill on screen: hold, post, next bill, open a posted bill, leave', async () => {
    TestBed.configureTestingModule({ providers: [{ provide: TitleStrategy, useExisting: PageTitle }] });
    const texts: Record<string, string> = { APP_NAME: 'CaratFlow', BILL_TITLE: 'Bill', BILL_TITLE_NO: 'Bill {{no}}', ELSEWHERE: 'Elsewhere' };
    TestBed.inject(MessageService).dictionary.set(
      Object.fromEntries(Object.entries(texts).map(([code, text]) => [code, { severity: 'INFO', displayType: 'INLINE', text }])),
    );
    const title = () => {
      TestBed.tick();
      return TestBed.inject(Title).getTitle();
    };
    const { paidBill, press, post, settle, goTo, url } = await render();
    expect(title()).toBe('Bill · CaratFlow');

    await paidBill();
    await press('F10'); // held: a draft has no invoice number yet
    expect(url()).toBe('/sales/bill/42');
    expect(title()).toBe('Bill · CaratFlow');

    await post();
    expect(title()).toBe('Bill MAIN/2627/000123 · CaratFlow');

    await TestBed.inject(ScreenActionRegistry).run('nextBill');
    await settle();
    expect(url()).toBe('/sales/bill/new');
    expect(title()).toBe('Bill · CaratFlow');

    await goTo('/sales/bill/42'); // the posted bill, opened again
    expect(title()).toBe('Bill MAIN/2627/000123 · CaratFlow');

    await goTo('/elsewhere'); // leaving: the bill is destroyed and takes its text with it
    expect(title()).toBe('Elsewhere · CaratFlow');
  });

  it('moves the URL to the saved bill before it posts', async () => {
    const { paidBill, post, url } = await render();
    let at = '';
    api.post.mockImplementationOnce(async () => {
      at = url();
      return { bill: posted(), alreadyPosted: false };
    });
    await paidBill();
    await post();
    expect(at).toBe('/sales/bill/42');
    expect(discardChanges).not.toHaveBeenCalled();
    expect(api.get).not.toHaveBeenCalled(); // the screen kept its bill
  });

  it('a double press sends one save and one post', async () => {
    const { paidBill, press, key, settle } = await render();
    await paidBill();
    await press('F9');
    key('F9');
    key('F9');
    key('Enter');
    await settle();
    expect(api.save).toHaveBeenCalledOnce();
    expect(api.post).toHaveBeenCalledOnce();
  });

  it('a lost answer sends the same post again; alreadyPosted is a success (also after an enveloped 500)', async () => {
    const { bill, paidBill, post, field } = await render();
    api.post.mockRejectedValueOnce(LOST).mockRejectedValueOnce(refusal(500, 'INTERNAL_ERROR'))
      .mockImplementationOnce(async () => ({ bill: posted(), alreadyPosted: true }));
    await paidBill();
    await post();
    expect(api.post.mock.calls).toEqual([[42, 1], [42, 1], [42, 1]]);
    expect(api.save).toHaveBeenCalledOnce();
    expect(field('invoiceNo')).toBe('MAIN/2627/000123');
    expect(bill.screenMessages()).toEqual([]);
  });

  it('says in the status bar which try of a post is under way', async () => {
    const { bill, paidBill, post, settle } = await render();
    const third = later<{ bill: InvoiceDto; alreadyPosted: boolean }>();
    api.post.mockRejectedValueOnce(LOST).mockRejectedValueOnce(LOST).mockImplementationOnce(() => third.promise);
    await paidBill();
    await post();
    expect(bill.tries()).toEqual({ n: 3, of: 4 });
    expect(bill.statusText()).toEqual(['BILL_TRYING_AGAIN']);
    third.resolve({ bill: posted(), alreadyPosted: true });
    await settle();
    expect(bill.tries()).toBeNull();
  });

  it('stays locked when no repeat is answered, until Alt+R gets one', async () => {
    const { bill, paidBill, post, press, field } = await render();
    api.post.mockRejectedValue(LOST);
    await paidBill();
    await post();
    expect(api.post).toHaveBeenCalledTimes(4);
    expect(bill.unknown()?.kind).toBe('post');
    expect(field('unknown')).toContain('BILL_POST_UNKNOWN');
    expect(bill.canPost()).toBe(false);
    expect(bill.canHold()).toBe(false);
    expect(bill.hasUnsavedChanges()).toBe(true);
    api.post.mockImplementation(async () => ({ bill: posted(), alreadyPosted: true }));
    await press('r', { altKey: true });
    expect(field('invoiceNo')).toBe('MAIN/2627/000123');
  });

  it("a server error keeps the server's text (with the trace id) in the banner", async () => {
    const { paidBill, post, field } = await render();
    api.post.mockRejectedValue(refusal(500, 'INTERNAL_ERROR'));
    await paidBill();
    await post();
    expect(field('unknown')).toContain('INTERNAL_ERROR');
  });

  it('BILL_PRICE_CHANGED shows both totals and never posts by itself', async () => {
    const { bill, paidBill, post, press } = await render();
    api.post.mockImplementationOnce(async () => {
      price[1] = 1100;
      throw refusal(409, 'BILL_PRICE_CHANGED', undefined, { oldNet: 1000, newNet: 1100 });
    });
    await paidBill();
    await post();
    expect(api.post).toHaveBeenCalledOnce();
    expect(bill.changedPrice()).toEqual({ oldNet: '1,000.00', newNet: '1,100.00' });
    expect(bill.canPost()).toBe(false); // not before the cashier accepts
    await press('a', { altKey: true });
    expect(bill.changedPrice()).toBeNull();
    expect(bill.totals()?.due?.text).toBe('100.00');
    expect(api.post).toHaveBeenCalledOnce();
  });

  it('stops before posting when saving priced a line differently, even at the same net payable', async () => {
    const { bill, paidBill, post, scanBox } = await render();
    api.save.mockImplementationOnce(async (body) => {
      const response = store(body);
      response.bill.lines[0]['makingAmount'] = 7;
      return response;
    });
    await paidBill();
    await post();
    expect(api.post).not.toHaveBeenCalled();
    expect(bill.changedPrice()).not.toBeNull();
    expect(document.activeElement).toBe(scanBox()); // the confirm panel is gone; no scan may be lost
  });

  it('reads a changed tag again, updates and marks its line, and does not post again', async () => {
    const { bill, scan, press, post } = await render();
    await scan('R1');
    await scan('R2');
    await press('F8');
    api.post.mockImplementationOnce(async () => {
      tags['R2'] = { ...tags['R2'], rowVersion: 5 };
      throw refusal(409, 'TAG_CHANGED_SINCE_SCAN', undefined, { tagNo: 'R2' });
    });
    await post();
    expect(api.tag).toHaveBeenCalledExactlyOnceWith(2);
    expect(bill.lines().rows().map((r) => r['tagRowVersion'])).toEqual([1, 5]);
    expect(bill.highlight()).toEqual([keyOf(bill, 2)]);
    expect(api.calculate.mock.lastCall![0].lines[1].tagRowVersion).toBe(5);
    expect(api.post).toHaveBeenCalledOnce();
  });

  it('marks the line of a tag that was sold elsewhere and removes it on Alt+X', async () => {
    const { bill, scan, press, post } = await render();
    await scan('R1');
    await scan('R2');
    await press('F8');
    const gone = refusal(422, 'TAG_NOT_AVAILABLE', 'lines[1].tagId', { tagNo: 'R2' });
    api.post.mockImplementationOnce(async () => {
      api.calculate.mockImplementation((body) => (body.lines.some((l) => l.tagId === 2) ? throwError(() => gone) : of(answer(body))));
      throw refusal(409, 'TAG_NOT_AVAILABLE', undefined, { tagNo: 'R2' });
    });
    await post();
    expect(bill.summaryErrors().map((e) => [e.rowKey, e.field])).toEqual([[keyOf(bill, 2), 'tagNo']]);
    expect(bill.unavailable()).toEqual([keyOf(bill, 2)]);
    await press('x', { altKey: true });
    expect(tagNos(bill)).toEqual(['R1']);
    expect(bill.summaryErrors()).toEqual([]);
    expect(bill.pricer.fresh()).toBe(true);
  });

  it('sends a field message to its cell', async () => {
    const { bill, scan, settle } = await render();
    await scan('R1');
    api.calculate.mockImplementation(() => throwError(() => refusal(422, 'DISCOUNT_TOO_HIGH', 'lines[0].discountAmount')));
    bill.lines().setCell(keyOf(bill, 1), 'discountAmount', 99999);
    await settle();
    expect(bill.summaryErrors().map((e) => [e.rowKey, e.field])).toEqual([[keyOf(bill, 1), 'discountAmount']]);
    expect(bill.canPost()).toBe(false);
  });
});

/** Clicks Close, then waits until the dialog is really gone (it has an exit animation). */
async function closeHeld(settle: () => Promise<void>) {
  document.querySelector<HTMLElement>('[data-cf-action="closeHeld"]')!.click();
  await vi.waitFor(() => expect(document.querySelector('app-held-bills')).toBeNull());
  await settle();
}

describe('holding', () => {
  it('saves, and posting later uses the version the last save returned', async () => {
    const { bill, paidBill, press, post, url } = await render();
    await paidBill();
    await press('F10');
    expect(api.save.mock.calls[0][0]).toMatchObject({ id: null, rowVersion: null, payments: [{ mode: 'CASH', amount: 1000 }] });
    expect(url()).toBe('/sales/bill/42');
    expect(bill.hasUnsavedChanges()).toBe(false);
    await post();
    expect(api.save.mock.calls[1][0]).toMatchObject({ id: 42, rowVersion: 1 });
    expect(api.post).toHaveBeenCalledExactlyOnceWith(42, 2);
  });

  it('a lost answer on a NEW bill sends the same save again, with the SAME key; the bill is held once', async () => {
    api.save.mockImplementationOnce(arrivesButLost);
    const { bill, paidBill, press, url } = await render();
    await paidBill();
    await press('F10');
    expect(api.save).toHaveBeenCalledTimes(2);
    const [first, second] = api.save.mock.calls.map(([body]) => body);
    expect(first.saveKey).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    expect(second).toEqual(first);
    expect(keys.size).toBe(1);
    expect(bill.unknown()).toBeNull();
    expect(bill.notices()).toEqual(['BILL_HELD']);
    expect(url()).toBe('/sales/bill/42');
    expect(bill.hasUnsavedChanges()).toBe(false);
  });

  it('every blank bill gets its own key, and a save with an id sends none', async () => {
    const { paidBill, press } = await render();
    await paidBill();
    await press('F10');
    await press('F10'); // the same bill again: it has an id now
    await press('n', { altKey: true });
    await paidBill();
    await press('F10');
    const [a, b, c] = api.save.mock.calls.map(([body]) => body);
    expect(b.id).toBe(42);
    expect(b.saveKey).toBeUndefined();
    expect(c.id).toBeNull();
    expect(c.saveKey).toBeTruthy();
    expect(c.saveKey).not.toBe(a.saveKey);
  });

  it('builds the key without crypto.randomUUID (missing on http://192.168.x.x)', async () => {
    vi.stubGlobal('crypto', { getRandomValues: (x: Uint8Array<ArrayBuffer>) => realCrypto.getRandomValues(x) });
    try {
      const { bill, paidBill, press } = await render();
      await paidBill();
      await press('F10');
      expect(api.save.mock.calls[0][0].saveKey).toMatch(/^[0-9a-f-]{36}$/);
      expect(bill.billId()).toBe(42);
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it('says in the status bar which try is under way, from the first lost answer on', async () => {
    const { bill, paidBill, press, settle } = await render();
    const second = later<InvoiceResponse>();
    api.save.mockRejectedValueOnce(LOST).mockImplementationOnce(() => second.promise);
    await paidBill();
    await press('F10');
    expect(bill.tries()).toEqual({ n: 2, of: 4 });
    expect(bill.statusText()).toEqual(['BILL_TRYING_AGAIN']);
    second.resolve(store(api.save.mock.calls[1][0]));
    await settle();
    expect(bill.tries()).toBeNull();
    expect(bill.statusText()).toEqual([]);
  });

  it('stays locked when no repeat of a new save is answered; Alt+R sends the same save again', async () => {
    api.save.mockRejectedValue(LOST);
    const { bill, paidBill, press, field } = await render();
    await paidBill();
    await press('F10');
    expect(api.save).toHaveBeenCalledTimes(4);
    expect(bill.unknown()?.kind).toBe('saveNew');
    expect(field('unknown')).toContain('BILL_SAVE_NEW_UNKNOWN');
    expect(bill.tries()).toBeNull(); // the banner says it now
    expect(bill.canHold()).toBe(false);
    api.save.mockImplementation(async (body) => store(body));
    await press('r', { altKey: true });
    expect(new Set(api.save.mock.calls.map(([body]) => body.saveKey)).size).toBe(1);
    expect(bill.unknown()).toBeNull();
    expect(bill.notices()).toEqual(['BILL_HELD']);
  });

  it('a held copy deleted meanwhile: says to hold again, and the next F10 holds it with the same key', async () => {
    api.save.mockRejectedValueOnce(refusal(409, 'CONCURRENCY_CONFLICT'));
    const { bill, paidBill, press } = await render();
    await paidBill();
    await press('F10');
    expect(bill.screenMessages()).toEqual(['BILL_SAVE_AGAIN']);
    expect(bill.billId()).toBeNull();
    await press('F10');
    const [first, second] = api.save.mock.calls.map(([body]) => body);
    expect(second.saveKey).toBe(first.saveKey);
    expect(bill.billId()).toBe(42);
  });

  it('the stored bill is not what was sent: shows it as stored and says the last changes were not saved', async () => {
    api.save.mockImplementationOnce(async (body) => {
      store({ ...body, custName: 'Held before' });
      throw LOST;
    });
    const { bill, paidBill, press, url } = await render();
    await paidBill();
    await press('F9');
    await press('F9');
    expect(bill.notices()).toEqual(['BILL_SAVED_DIFFERENT']);
    expect(bill.customerValue()['custName']).toBe('Held before');
    expect(url()).toBe('/sales/bill/42');
    expect(api.post).not.toHaveBeenCalled();
  });

  it('the stored bill was posted meanwhile: shows it, posts nothing', async () => {
    api.save.mockImplementationOnce(async (body) => {
      store(body);
      posted();
      throw LOST;
    });
    const { bill, paidBill, press, field, url } = await render();
    await paidBill();
    await press('F9');
    await press('F9');
    expect(field('invoiceNo')).toBe('MAIN/2627/000123');
    expect(bill.notices()).toEqual(['BILL_ALREADY_POSTED']);
    expect(url()).toBe('/sales/bill/42');
    expect(api.post).not.toHaveBeenCalled();
  });

  it('F9 whose save lost its answer: the repeat passes the price check and the bill is posted once', async () => {
    api.save.mockImplementationOnce(arrivesButLost);
    const { bill, paidBill, post, field } = await render();
    await paidBill();
    await post();
    expect(api.save).toHaveBeenCalledTimes(2);
    expect(api.post).toHaveBeenCalledExactlyOnceWith(42, 1);
    expect(field('invoiceNo')).toBe('MAIN/2627/000123');
    expect(bill.priceChange()).toBeNull();
  });

  it('Alt+R after an F9 whose save got no answer only holds the bill: no post, "press F9"', async () => {
    api.save.mockRejectedValue(LOST);
    const { bill, paidBill, post, press } = await render();
    await paidBill();
    await post();
    expect(bill.unknown()?.kind).toBe('saveNew');
    api.save.mockImplementation(async (body) => store(body));
    await press('r', { altKey: true });
    expect(bill.billId()).toBe(42);
    expect(stored!.status).toBe('DRAFT');
    expect(bill.mode()).toBe('Add');
    expect(bill.notices()).toEqual(['BILL_HELD_POST_NOW']);
    expect(api.post).not.toHaveBeenCalled();
  });

  it('the Close button of the held bills leaves the bill alone', async () => {
    const { bill, paidBill, press, settle, url } = await render();
    await paidBill();
    await press('F10');
    await press('l', { altKey: true });
    await closeHeld(settle);
    expect(url()).toBe('/sales/bill/42');
    expect(api.get).not.toHaveBeenCalled();
    expect(tagNos(bill)).toEqual(['R1']);
  });

  describe('a lost answer on an existing draft reads the bill instead of saving again', () => {
    const lostSave = async (arrived: boolean, changedElsewhere = false) => {
      const screen = await render();
      await screen.paidBill();
      await screen.press('F10');
      api.save.mockImplementationOnce(async (body) => {
        if (arrived) store(body);
        if (changedElsewhere) store({ ...body, custName: 'Someone else' });
        throw LOST;
      });
      return screen;
    };

    it('goes on with the stored version when the save did arrive', async () => {
      const { post, field } = await lostSave(true);
      await post();
      expect(api.save).toHaveBeenCalledTimes(2);
      expect(api.get).toHaveBeenCalledExactlyOnceWith(42);
      expect(api.post).toHaveBeenCalledExactlyOnceWith(42, 2);
      expect(field('invoiceNo')).toBe('MAIN/2627/000123');
    });

    it('says it was not saved when it did not, and posts nothing', async () => {
      const { bill, post } = await lostSave(false);
      await post();
      expect(bill.screenMessages()).toEqual(['BILL_NOT_SAVED']);
      expect(bill.unknown()).toBeNull();
      expect(api.post).not.toHaveBeenCalled();
    });

    it('says so when someone else changed the bill', async () => {
      const { bill, post } = await lostSave(false, true);
      await post();
      expect(bill.screenMessages()).toEqual(['BILL_CHANGED_ELSEWHERE']);
      expect(api.post).not.toHaveBeenCalled();
    });
  });

  it('a PAN warning for a walk-in says what to do, and Hold works with it', async () => {
    warnings = [{ code: 'PAN_REQUIRED', field: 'pan', text: 'PAN needed', displayType: 'INLINE', severity: 'WARNING' }];
    const { bill, paidBill, press } = await render();
    await paidBill();
    expect(bill.warnings()).toEqual(['PAN needed BILL_PAN_WALK_IN']);
    await press('F10');
    expect(api.save).toHaveBeenCalledOnce();
    expect(bill.billId()).toBe(42);
  });
});

describe('stored bills', () => {
  const BODY: InvoiceRequest = {
    id: null, rowVersion: null, partyId: null, custName: 'Asha', custPhone: null, custAddress: null, custStateCode: '24',
    lines: [{ tagId: 1, tagRowVersion: 1, discountAmount: 0 }], oldGold: [], payments: [], restOnUdhaar: false,
  };

  it("opens a held bill at today's price and shows both totals", async () => {
    store(BODY);
    price[1] = 1200;
    const { bill, field } = await render(42);
    expect(bill.mode()).toBe('Add');
    expect(field('netPayable')).toBe('₹ 1,200.00');
    expect(bill.heldPrice()).toEqual({ held: '1,000.00', now: '1,200.00' });
    expect(bill.hasUnsavedChanges()).toBe(false);
  });

  it('the held price is about the unchanged bill only: another item is not a new rate', async () => {
    store(BODY);
    const { bill, scan, field } = await render(42);
    expect(bill.heldPrice()).toBeNull();
    await scan('R2');
    expect(field('netPayable')).toBe('₹ 3,000.00');
    expect(bill.heldPrice()).toBeNull();
  });

  it('a held price that did change is gone for good once the cashier changes the bill', async () => {
    store(BODY);
    price[1] = 1200;
    const { bill, scan, settle } = await render(42);
    expect(bill.heldPrice()).toEqual({ held: '1,000.00', now: '1,200.00' });
    await scan('R2');
    expect(bill.heldPrice()).toBeNull();
    bill.lines().deleteRow(keyOf(bill, 2)); // the same content as when it was opened
    await settle();
    expect(bill.heldPrice()).toBeNull();
  });

  it('a bill changed before its first price came has no held price to compare', async () => {
    store(BODY);
    api.calculate.mockImplementationOnce(() => throwError(() => LOST));
    const { bill, scan } = await render(42);
    await scan('R2');
    expect(bill.pricer.fresh()).toBe(true);
    expect(bill.heldPrice()).toBeNull();
  });

  it('is read-only without sales.bill: no scan box, no Hold or Post, no pricing', async () => {
    permissions = new Set<PermissionName>([Permission.salesView]);
    store(BODY);
    const { bill, at, press, field } = await render(42);
    expect(bill.mode()).toBe('Detail');
    expect(at('#bill-scan')).toBeNull();
    expect(at('[data-cf-action="post"]')).toBeNull();
    await press('F10');
    await press('F9');
    expect(api.save).not.toHaveBeenCalled();
    expect(api.calculate).not.toHaveBeenCalled();
    expect(field('netPayable')).toBe('₹ 1,000.00');
  });

  it('shows a posted bill read-only, and Alt+N starts the next one in the scan box', async () => {
    store(BODY);
    posted();
    const { bill, press, field, scanBox, url } = await render(42);
    expect(bill.editable()).toBe(false);
    expect(field('invoiceNo')).toBe('MAIN/2627/000123');
    await press('n', { altKey: true });
    expect(url()).toBe('/sales/bill/new');
    expect(tagNos(bill)).toEqual([]);
    expect(document.activeElement).toBe(scanBox());
  });
});

describe('customer', () => {
  it('a party picked by its code fills and locks the details; clearing it frees them again', async () => {
    const { bill, scan, press, type } = await render();
    await scan('R1');
    await press('2', { altKey: true });
    const http = TestBed.inject(HttpTestingController);
    const box = document.activeElement as HTMLInputElement;
    box.value = 'P001';
    box.dispatchEvent(new Event('input', { bubbles: true }));
    box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    await new Promise((r) => setTimeout(r, 20));
    const row = { id: 5, partyCode: 'P001', name: 'Meena Shah', phone: '9876543210', stateCode: '27', gstin: null };
    for (const call of http.match((r) => r.url.includes('lookup/party.customer'))) {
      if (!call.cancelled) call.flush({ success: true, data: { rows: [row], total: 1 }, messages: [], traceId: 't', timestamp: '' });
    }
    await new Promise((r) => setTimeout(r, 20));
    await press('F10');

    expect(bill.customerValue()).toMatchObject({ partyId: 5, partyName: 'Meena Shah', custName: 'Meena Shah', custStateCode: '27' });
    // Only the id is sent: the server reads the party itself.
    expect(api.save.mock.lastCall![0]).toMatchObject({ partyId: 5, custName: null, custPhone: null, custStateCode: null });
    expect(bill.customer().engine.stateOf('custName')?.editable).toBe(false);

    bill.customer().focusFirst();
    await type('');
    expect(bill.customerValue()).toMatchObject({ partyId: null, custName: null, custAddress: null });
    expect(bill.customer().engine.stateOf('custName')?.editable).toBe(true);
  });

  it('a walk-in on a stored bill is not shown as a party', async () => {
    store({ id: null, rowVersion: null, partyId: null, custName: 'Asha', custPhone: null, custAddress: null, custStateCode: '24',
      lines: [{ tagId: 1, tagRowVersion: 1, discountAmount: 0 }], oldGold: [], payments: [], restOnUdhaar: false });
    posted();
    const { field } = await render(42);
    expect(field('partyId')).not.toContain('Asha');
    expect(field('custName')).toContain('Asha');
  });
});

describe('leaving while an answer is on its way', () => {
  interface Posted { bill: InvoiceDto; alreadyPosted: boolean }
  beforeEach(() => {
    ask.mockResolvedValue(true);
    discardChanges.mockResolvedValue(true);
  });

  const question = (message: string) => expect.objectContaining({ title: 'BILL_LEAVE_TITLE', message });

  it('asks the question that is true: a post or save under way is not "discarded"', async () => {
    ask.mockResolvedValue(false);
    const { bill, paidBill, press, post, goTo, url } = await render();
    await paidBill();
    await goTo('/sales/bill/77');
    expect(discardChanges).toHaveBeenCalledOnce(); // only typed: nothing was sent yet
    expect(ask).not.toHaveBeenCalled();

    await goTo('/sales/bill/new');
    await paidBill();
    api.save.mockRejectedValue(LOST);
    await press('F10');
    expect(bill.unknown()?.kind).toBe('saveNew');
    await press('n', { altKey: true });
    expect(ask).toHaveBeenLastCalledWith(question('BILL_LEAVE_SAVE'));
    expect(bill.unknown()?.kind).toBe('saveNew'); // stayed
    api.save.mockImplementation(async (body) => store(body));
    bill.unknown.set(null);

    api.post.mockRejectedValue(LOST);
    await post();
    expect(bill.unknown()?.kind).toBe('post');
    await goTo('/sales/bill/77');
    expect(ask).toHaveBeenLastCalledWith(question('BILL_LEAVE_POST'));
    expect(url()).toBe('/sales/bill/42');

    const again = later<Posted>();
    api.post.mockImplementationOnce(() => again.promise);
    await press('r', { altKey: true });
    expect(bill.busy()).toBe('posting');
    await goTo('/sales/bill/77');
    expect(ask).toHaveBeenCalledTimes(3);
    expect(ask).toHaveBeenLastCalledWith(question('BILL_LEAVE_POST'));
    expect(discardChanges).toHaveBeenCalledOnce();
  });

  it('a late post answer does not replace the next bill', async () => {
    const { bill, paidBill, post, goTo, scan, url } = await render();
    const answered = later<Posted>();
    api.post.mockImplementationOnce(() => answered.promise);
    await paidBill();
    await post();
    await goTo('/sales/bill/new');
    await scan('R2');
    answered.resolve({ bill: posted(), alreadyPosted: false });
    await scan('R3');
    expect(url()).toBe('/sales/bill/new');
    expect(bill.stored()).toBeNull();
    expect(tagNos(bill)).toEqual(['R2', 'R3']);
  });

  it.each(['refused', 'answered'] as const)('a late save that is %s changes nothing on the next bill', async (how) => {
    const { bill, paidBill, press, goTo, scan, settle, url } = await render();
    const saved = later<InvoiceResponse>();
    api.save.mockImplementationOnce(() => saved.promise);
    await paidBill();
    await press('F10');
    await goTo('/sales/bill/new');
    // Same route, so leave through another bill: only then is it another bill for the screen.
    store({ ...api.save.mock.calls[0][0], id: 77 });
    await goTo('/sales/bill/77');
    await goTo('/sales/bill/new');
    await scan('R2');
    if (how === 'refused') saved.reject(refusal(422, 'DISCOUNT_TOO_HIGH'));
    else saved.resolve(store(api.save.mock.calls[0][0]));
    await settle();
    expect(url()).toBe('/sales/bill/new');
    expect(bill.billId()).toBeNull();
    expect(bill.screenMessages()).toEqual([]);
    expect(bill.notices()).toEqual([]);
    expect(tagNos(bill)).toEqual(['R2']);
  });

  it('a late check of a lost save changes nothing on the next bill', async () => {
    const { bill, paidBill, press, goTo, scan, settle } = await render();
    await paidBill();
    await press('F10');
    const read = later<InvoiceDto>();
    api.save.mockRejectedValueOnce(LOST);
    api.get.mockImplementationOnce(() => read.promise);
    await press('F10');
    await goTo('/sales/bill/new');
    await scan('R2');
    read.resolve({ ...stored!, status: 'POSTED', invoiceNo: 'OLD' });
    await settle();
    expect(bill.stored()).toBeNull();
    expect(tagNos(bill)).toEqual(['R2']);
  });

  it.each(['another bill', 'another screen'] as const)('stops repeating a new save after moving to %s', async (to) => {
    const { bill, paidBill, press, goTo, destroy } = await render();
    bill.retryDelays = [300, 300, 300];
    api.save.mockRejectedValue(LOST);
    await paidBill();
    await press('F10');
    expect(bill.tries()).toEqual({ n: 2, of: 4 });
    if (to === 'another bill') await goTo('/sales/bill/77');
    else destroy();
    const sent = api.save.mock.calls.length;
    expect(sent).toBe(1);
    await new Promise((r) => setTimeout(r, 1000));
    expect(api.save.mock.calls.length).toBe(sent);
  });

  it.each(['another bill', 'another screen'] as const)('stops repeating a post after moving to %s', async (to) => {
    const { bill, paidBill, post, goTo, destroy } = await render();
    bill.retryDelays = [30, 30, 30];
    api.post.mockRejectedValue(LOST);
    await paidBill();
    await post();
    if (to === 'another bill') await goTo('/sales/bill/new');
    else destroy();
    const sent = api.post.mock.calls.length;
    await new Promise((r) => setTimeout(r, 120));
    expect(api.post.mock.calls.length).toBe(sent);
  });

  it("the next bill can be posted while the old one's post is unfinished; each bill is posted once", async () => {
    const { bill, paidBill, press, key, goTo, settle, field } = await render();
    const answered = later<Posted>();
    api.post.mockImplementationOnce(() => answered.promise);
    await paidBill();
    await press('F9');
    key('F9');
    key('F9'); // two confirms of the SAME bill
    await settle();
    await press('F9');
    expect(api.post.mock.calls).toEqual([[42, 1]]);

    await goTo('/sales/bill/new');
    const old = stored!;
    api.save.mockImplementationOnce(async (body) => {
      const response = store(body);
      stored = response.bill = { ...response.bill, id: 43 };
      return response;
    });
    await paidBill();
    await press('F9');
    key('F9');
    key('F9');
    await settle();
    expect(api.post.mock.calls).toEqual([[42, 1], [43, 2]]);
    expect(field('invoiceNo')).toBe('MAIN/2627/000123');
    answered.resolve({ bill: { ...old, status: 'POSTED', invoiceNo: 'OLD' }, alreadyPosted: false });
    await settle();
    expect(field('invoiceNo')).toBe('MAIN/2627/000123');
    expect(bill.busy()).toBeNull();
  });

  it("the old bill's answer does not unlock the next bill while that one is being saved", async () => {
    const { bill, paidBill, post, press, goTo, settle } = await render();
    const old = later<Posted>();
    api.post.mockImplementationOnce(() => old.promise);
    await paidBill();
    await post();
    await goTo('/sales/bill/new');
    await paidBill();
    const saving = later<InvoiceResponse>();
    api.save.mockImplementationOnce(() => saving.promise);
    await press('F10');
    expect(bill.busy()).toBe('saving');
    old.reject(refusal(422, 'RATE_NOT_SET'));
    await settle();
    expect(bill.busy()).toBe('saving');
    expect(bill.canHold()).toBe(false);
  });
});

it('makes a full bill with the keyboard only', async () => {
  const { bill, scan, press, type, field, scanBox } = await render();
  const focused = () => document.activeElement!.closest<HTMLElement>('td')?.dataset['cfField'];
  /** Enter until the cursor is in this cell (a select or a skipped cell takes a different number of presses). */
  const enterTo = async (cell: string) => {
    for (let i = 0; i < 6 && focused() !== cell; i++) await press('Enter');
    expect(focused()).toBe(cell);
  };
  await scan('R1');
  await scan('R2');

  await press('2', { altKey: true }); // customer: a walk-in, so the party stays empty
  await press('Enter');
  await type('Asha Patel');
  await press('Enter');
  await type('9876543210');

  await press('3', { altKey: true }); // discount on the first line
  await press('5');
  await type('50');
  await press('Enter');

  await press('4', { altKey: true }); // opens old gold
  expect(bill.goldOpen()).toBe(true);
  await press('c');
  await type('old chain');
  await enterTo('grossWt');
  await press('4');
  await enterTo('touchPercent');
  await press('9');
  await type('90');
  await press('Enter');
  expect(bill.gold().rows()[0]).toMatchObject({ description: 'old chain', metalType: 'GOLD', grossWt: 4, touchPercent: 90, amount: 400 });
  expect(field('netPayable')).toBe('₹ 2,550.00');

  await press('F8');
  await type('3000');
  expect(bill.change()).toMatchObject({ short: false, text: '450.00' });
  await press('F9');
  await press('F9');

  expect(api.save.mock.calls[0][0]).toMatchObject({
    custName: 'Asha Patel', custPhone: '9876543210',
    lines: [{ tagId: 1, discountAmount: 50 }, { tagId: 2, discountAmount: 0 }],
    oldGold: [{ description: 'old chain', grossWt: 4 }], payments: [{ mode: 'CASH', amount: 2550 }],
  });
  expect(field('invoiceNo')).toBe('MAIN/2627/000123');
  expect(bill.given()).toEqual({ received: '3,000.00', change: '450.00' });
  await press('Enter'); // a late scanner Enter must not clear the number
  expect(field('invoiceNo')).toBe('MAIN/2627/000123');

  await press('n', { altKey: true });
  expect(document.activeElement).toBe(scanBox());
  expect(tagNos(bill)).toEqual([]);
});

describe('printing', () => {
  const ctrlP = { ctrlKey: true } as const;
  const shownCodes = () => {
    const spy = vi.spyOn(TestBed.inject(MessageService), 'showCode');
    return () => spy.mock.calls.map((c) => c[0]);
  };
  const openPosted = async () => {
    stored = priced({ id: 42, rowVersion: 2, partyId: null, custName: null, custPhone: null, custAddress: null, custStateCode: null,
      lines: [{ tagId: 1, tagRowVersion: 1, discountAmount: 0 }], oldGold: [], payments: [{ mode: 'CASH', amount: 1000, reference: null }], restOnUdhaar: false },
      { id: 42, rowVersion: 2 });
    posted();
    return render(42);
  };

  it('a posted bill opened by its address has the cursor on the bill (its posted panel), not nowhere', async () => {
    const { at } = await openPosted();
    expect(at('[data-cf-part="posted"]')).not.toBeNull();
    expect(document.activeElement).toBe(at('[data-cf-part="posted"]'));
  });

  it('Ctrl+P on a draft says "Post the bill first", prints nothing and never lets the browser print the screen', async () => {
    const codes = shownCodes();
    const { scan, key, settle } = await render();
    await scan('R1');
    const event = new KeyboardEvent('keydown', { key: 'p', ctrlKey: true, bubbles: true, cancelable: true });
    document.activeElement!.dispatchEvent(event); // from inside the scan box: Ctrl fires while typing
    await settle();
    expect(event.defaultPrevented).toBe(true);
    expect(codes()).toEqual(['BILL_PRINT_POST_FIRST']);
    expect(api.print).not.toHaveBeenCalled();
    expect(printer.print).not.toHaveBeenCalled();
    key('Escape');
  });

  it('Ctrl+P in the post confirmation is still claimed: "Post the bill first"', async () => {
    const codes = shownCodes();
    const { paidBill, press, at } = await render();
    await paidBill();
    await press('F9');
    expect(at('[data-cf-action="confirmPost"]')).not.toBeNull();
    const event = new KeyboardEvent('keydown', { key: 'p', ctrlKey: true, bubbles: true, cancelable: true });
    document.activeElement!.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    await press('Escape');
    expect(codes()).toEqual(['BILL_PRINT_POST_FIRST']);
    expect(api.print).not.toHaveBeenCalled();
  });

  it('a post still running says to wait for it, not "Post the bill first"', async () => {
    const codes = shownCodes();
    const answered = later<{ bill: InvoiceDto; alreadyPosted: boolean }>();
    api.post.mockReturnValueOnce(answered.promise);
    const { paidBill, post, press, settle } = await render();
    await paidBill();
    await post();
    await press('p', ctrlP);
    expect(codes()).toEqual(['BILL_PRINT_WAIT_POST']);
    answered.resolve({ bill: posted(), alreadyPosted: false });
    await settle();
  });

  it('does not print by itself after a post; Ctrl+P then prints the posted bill and the focus comes back', async () => {
    const { paidBill, post, press, at } = await render();
    await paidBill();
    await post();
    expect(api.print).not.toHaveBeenCalled();
    const panel = at('[data-cf-part="posted"]')!;
    expect(document.activeElement).toBe(panel);

    await press('p', ctrlP);
    expect(api.print).toHaveBeenCalledExactlyOnceWith(42);
    expect(printer.print).toHaveBeenCalledOnce();
    expect(printer.print.mock.calls[0][0].bill.invoiceNo).toBe('MAIN/2627/000123');
    expect(printer.print.mock.calls[0][1]).toBe('A4');
    expect(document.activeElement).toBe(panel); // Alt+N works at once
  });

  it('the Print button prints on the remembered paper; the paper choice is remembered', async () => {
    const { at, settle } = await openPosted();
    at<HTMLButtonElement>('[data-cf-action="paperA5"]')!.click();
    await settle();
    expect(printer.setSize).toHaveBeenCalledWith('A5');
    expect(at('[data-cf-action="paperA5"]')!.getAttribute('aria-pressed')).toBe('true');
    at<HTMLButtonElement>('[data-cf-action="print"]')!.click();
    await settle();
    expect(printer.print.mock.calls[0][1]).toBe('A5');
  });

  it('one print at a time', async () => {
    const answer = later<InvoicePrint>();
    api.print.mockReturnValueOnce(answer.promise);
    const { press, settle, at } = await openPosted();
    await press('p', ctrlP);
    await press('p', ctrlP);
    at<HTMLButtonElement>('[data-cf-action="print"]')!.click();
    expect(api.print).toHaveBeenCalledOnce();
    expect(at<HTMLButtonElement>('[data-cf-action="print"]')!.disabled).toBe(true);
    answer.resolve({ copyNo: 1, bill: stored!, taxSummary: [], sums: {} as InvoicePrint['sums'] });
    await settle();
    expect(printer.print).toHaveBeenCalledOnce();
  });

  it('no answer from the print call: says so, prints nothing, and the next Ctrl+P tries again', async () => {
    const codes = shownCodes();
    api.print.mockRejectedValueOnce(LOST);
    const { press } = await openPosted();
    await press('p', ctrlP);
    expect(codes()).toEqual(['BILL_PRINT_NO_ANSWER']);
    expect(printer.print).not.toHaveBeenCalled();
    await press('p', ctrlP);
    expect(api.print).toHaveBeenCalledTimes(2);
    expect(printer.print).toHaveBeenCalledOnce();
  });

  it('the print page fails to load: says so, asks the server nothing (no copy counted), and the next try is copy 1', async () => {
    const codes = shownCodes();
    printer.load.mockRejectedValueOnce(new TypeError('Failed to fetch dynamically imported module'));
    const { press, at } = await openPosted();
    const button = at<HTMLButtonElement>('[data-cf-action="print"]')!;
    button.focus();
    await press('p', ctrlP);
    expect(codes()).toEqual(['BILL_PRINT_LOAD_FAILED']);
    expect(api.print).not.toHaveBeenCalled();
    expect(printer.print).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(button); // the focus comes back

    await press('p', ctrlP);
    expect(printer.load).toHaveBeenCalledTimes(2);
    expect(api.print).toHaveBeenCalledOnce(); // the only copy the server counted
    expect(printer.print).toHaveBeenCalledOnce();
    expect(printer.print.mock.calls[0][0].copyNo).toBe(1);
  });

  it('printing fails after the server counted the copy: says which copy was counted', async () => {
    api.print.mockImplementationOnce(async () => ({ copyNo: 3, bill: stored!, taxSummary: [], sums: {} as InvoicePrint['sums'] }));
    printer.print.mockRejectedValueOnce(new Error('render failed'));
    const show = vi.spyOn(TestBed.inject(MessageService), 'showCode');
    const { press } = await openPosted();
    await press('p', ctrlP);
    expect(show.mock.calls).toEqual([['BILL_PRINT_FAILED', { n: 3 }]]);
  });

  it('the next bill is opened while the print page loads: the old bill is not sent to the server (no copy counted)', async () => {
    const loaded = later<void>();
    printer.load.mockReturnValueOnce(loaded.promise);
    const codes = shownCodes();
    const { press, at, settle } = await openPosted();
    await press('p', ctrlP);
    expect(at<HTMLButtonElement>('[data-cf-action="print"]')!.disabled).toBe(true); // printing already, during the load
    await press('p', ctrlP);
    expect(printer.load).toHaveBeenCalledOnce(); // one print at a time, also while loading
    await press('n', { altKey: true });
    loaded.resolve();
    await settle();
    expect(api.print).not.toHaveBeenCalled();
    expect(printer.print).not.toHaveBeenCalled();
    expect(codes()).toEqual([]);
  });

  it('a refusal shows the server\'s message and prints nothing', async () => {
    const dispatch = vi.spyOn(TestBed.inject(MessageService), 'dispatchMany');
    api.print.mockRejectedValueOnce(refusal(409, 'INVOICE_NOT_POSTED'));
    const { press } = await openPosted();
    await press('p', ctrlP);
    expect(dispatch.mock.calls[0][0].map((m) => m.code)).toEqual(['INVOICE_NOT_POSTED']);
    expect(printer.print).not.toHaveBeenCalled();
  });

  it('a user without sales.bill is told they may not print, and sees no Print button', async () => {
    permissions.delete(Permission.salesBill);
    const codes = shownCodes();
    const { press, at } = await openPosted();
    expect(at('[data-cf-action="print"]')).toBeNull();
    await press('p', ctrlP);
    expect(codes()).toEqual(['BILL_PRINT_NOT_ALLOWED']);
    expect(api.print).not.toHaveBeenCalled();
  });

  it('a bill posted before the seller snapshot is not sent to the server at all', async () => {
    const codes = shownCodes();
    stored = { ...priced({ id: 42, rowVersion: 2, partyId: null, custName: null, custPhone: null, custAddress: null, custStateCode: null,
      lines: [], oldGold: [], payments: [], restOnUdhaar: false }, { id: 42 }), status: 'POSTED', invoiceNo: 'MAIN/2526/000001', seller: null };
    const { press } = await render(42);
    await press('p', ctrlP);
    expect(codes()).toEqual(['INVOICE_NO_SELLER_DETAILS']);
    expect(api.print).not.toHaveBeenCalled();
  });

  it('the fallback line for the browser\'s own print is set while the counter is on screen, and removed after', async () => {
    const { destroy } = await render();
    expect(document.body.classList).toContain('cf-bill-screen');
    expect(document.body.style.getPropertyValue('--cf-print-fallback')).toBe('"BILL_PRINT_USE_BUTTON"');
    destroy();
    expect(document.body.classList).not.toContain('cf-bill-screen');
    expect(document.body.style.getPropertyValue('--cf-print-fallback')).toBe('');
  });
});

describe('voiding (F4)', () => {
  const ctrlP = { ctrlKey: true } as const;
  /** A posted bill of 1,000 paid in cash, opened from the list. */
  const storePosted = (over: Partial<InvoiceDto> = {}) => {
    stored = priced({ id: 42, rowVersion: 2, partyId: null, custName: null, custPhone: null, custAddress: null, custStateCode: null,
      lines: [{ tagId: 1, tagRowVersion: 1, discountAmount: 0 }], oldGold: [], payments: [{ mode: 'CASH', amount: 1000, reference: null }], restOnUdhaar: false },
      { id: 42, rowVersion: 2, ...over });
    posted();
  };
  const openPosted = async (over: Partial<InvoiceDto> = {}) => {
    storePosted(over);
    return render(42);
  };
  /** What the server stores for a void. */
  const voidedBy = (body: VoidRequest) => (stored = {
    ...stored!, status: 'VOID', rowVersion: stored!.rowVersion! + 1,
    void: { reason: body.reason, voidedAt: '2026-12-23T06:30:00Z', voidedBy: 'cashier', oldGoldReturned: null,
      refunds: body.refunds.map((r) => ({ ...r, refundedOn: '2026-12-23' })) },
  });
  const SENT: VoidRequest = { rowVersion: 2, reason: 'Wrong customer', refunds: [{ mode: 'CASH', amount: 1000, reference: null }], oldGoldReturned: false };
  /** The first F4 is let go: only now does the next F4 count. */
  const release = () => document.activeElement!.dispatchEvent(new KeyboardEvent('keyup', { key: 'F4', bubbles: true }));
  /** F4, the reason, F4 let go: the panel is ready to confirm. */
  const askVoid = async (r: Awaited<ReturnType<typeof openPosted>>) => {
    await r.press('F4');
    await r.type('Wrong customer');
    release();
  };

  beforeEach(() => {
    permissions.add(Permission.salesVoid);
    api.void.mockImplementation(async (_id, body) => ({ bill: voidedBy(body), alreadyVoided: false }));
  });

  it('without sales.void there is no Void button and F4 does nothing', async () => {
    permissions.delete(Permission.salesVoid);
    const { at, press, bill } = await openPosted();
    expect(at('[data-cf-action="void"]')).toBeNull();
    await press('F4');
    expect(bill.voidOpen()).toBe(false);
    expect(at('[data-cf-part="void"]')).toBeNull();
  });

  it('F4 opens the panel at the reason; Enter never voids; a second F4 only after the first was let go', async () => {
    const r = await openPosted();
    const { at, key, press, settle, type, field } = r;
    expect(at('[data-cf-action="void"]')).not.toBeNull();
    key('F4'); // down, and not let go
    await settle();
    expect(at('[data-cf-part="void"]')).not.toBeNull();
    expect(at('[data-cf-part="void"]')!.contains(document.activeElement)).toBe(true); // the reason
    await type('Wrong customer');
    await press('Enter');
    key('F4'); // the first F4 was never let go
    await settle();
    expect(api.void).not.toHaveBeenCalled();

    await press('F4', { repeat: true }); // a held key's repeats never count
    expect(api.void).not.toHaveBeenCalled();
    release();
    await press('F4');
    expect(api.void).toHaveBeenCalledExactlyOnceWith(42, SENT);
    expect(at('[data-cf-part="void"]')).toBeNull();
    expect(field('postedStatus')).toBe('BILL_STATUS_VOID');
    expect(field('voidReason')).toBe('Wrong customer');
    expect(field('voidRefunds')).toContain('1,000.00');
    expect(at('[data-cf-action="void"]')).toBeNull(); // a VOID bill can't be voided again
  });

  it('holding F4 on the posted bill opens the panel once and never confirms', async () => {
    const { press, key, settle, bill } = await openPosted();
    key('F4'); // down, and held: no key-up
    await settle();
    for (let i = 0; i < 5; i++) await press('F4', { repeat: true });
    key('F4'); // a remote desktop's repeat without the flag: still no release
    await settle();
    expect(bill.voidOpen()).toBe(true);
    expect(api.void).not.toHaveBeenCalled();
  });

  it('F4 while the refund mode dropdown has the focus confirms the void and opens no dropdown', async () => {
    const r = await openPosted();
    await askVoid(r);
    r.at('[data-cf-part="void"] td[data-cf-field="mode"]')!.dispatchEvent(new MouseEvent('dblclick', { bubbles: true }));
    await r.settle();
    expect(document.activeElement!.closest('mat-select')).not.toBeNull();
    await r.press('F4');
    expect(api.void).toHaveBeenCalledExactlyOnceWith(42, SENT);
    expect(document.querySelector('.mat-mdc-select-panel')).toBeNull();
  });

  it('Esc goes back and nothing is sent', async () => {
    const r = await openPosted();
    await askVoid(r);
    await r.press('Escape');
    expect(r.bill.voidOpen()).toBe(false);
    expect(api.void).not.toHaveBeenCalled();
    expect(r.field('postedStatus')).toBe('BILL_POSTED');
  });

  it('a refusal stays in the panel; the next try needs a new, released F4', async () => {
    api.void.mockRejectedValueOnce(refusal(422, 'VOID_REFUND_MISMATCH', 'refunds'));
    const r = await openPosted();
    await askVoid(r);
    r.key('F4'); // down, and still held when the refusal comes
    await r.settle();
    expect(r.bill.voidOpen()).toBe(true);
    expect(r.field('voidMessages')).toContain('VOID_REFUND_MISMATCH');
    r.key('F4'); // the same key, still held (a repeat without the flag)
    await r.settle();
    expect(api.void).toHaveBeenCalledTimes(1);
    release();
    await r.press('F4');
    expect(api.void).toHaveBeenCalledTimes(2);
    expect(r.field('postedStatus')).toBe('BILL_STATUS_VOID');
  });

  it('a lost answer: the panel closes, the banner says so, printing waits, and Alt+R sends the very same void again', async () => {
    const shown = vi.spyOn(TestBed.inject(MessageService), 'showCode');
    api.void.mockRejectedValue(LOST);
    const r = await openPosted();
    await askVoid(r);
    await r.press('F4');
    expect(api.void).toHaveBeenCalledTimes(4); // the first try and the automatic repeats
    for (const call of api.void.mock.calls) expect(call).toEqual([42, SENT]);
    expect(r.bill.voidOpen()).toBe(false);
    expect(r.field('unknown')).toContain('BILL_VOID_UNKNOWN');
    await r.press('p', ctrlP);
    expect(shown.mock.calls.map((c) => c[0])).toContain('BILL_PRINT_WAIT_VOID');
    expect(api.print).not.toHaveBeenCalled();

    // The void had arrived: the server answers the repeat of ours as done, never a second refund.
    api.void.mockImplementation(async (_id, body) => ({ bill: voidedBy(body), alreadyVoided: true }));
    await r.press('r', { altKey: true });
    expect(api.void).toHaveBeenLastCalledWith(42, SENT);
    expect(r.field('unknown')).toBeUndefined();
    expect(r.field('postedStatus')).toBe('BILL_STATUS_VOID');
  });

  it('voided by someone else first: a loud stop with the server\'s words, and the bill as it is now', async () => {
    api.void.mockImplementationOnce(async (_id, body) => {
      voidedBy({ ...body, reason: 'Their reason' });
      throw refusal(409, 'INVOICE_ALREADY_VOIDED');
    });
    const r = await openPosted();
    await askVoid(r);
    await r.press('F4');
    expect(r.field('voidStop')).toContain('INVOICE_ALREADY_VOIDED');
    expect(r.bill.voidOpen()).toBe(false);
    expect(r.field('postedStatus')).toBe('BILL_STATUS_VOID');
    expect(r.field('voidReason')).toBe('Their reason');
  });

  it('a VOID bill prints the VOID copy', async () => {
    storePosted();
    voidedBy(SENT);
    const r = await render(42);
    await r.press('p', ctrlP);
    expect(printer.print).toHaveBeenCalledOnce();
    expect(printer.print.mock.calls[0][0].bill.status).toBe('VOID');
  });
});

describe('estimates (D19)', () => {
  const ESTIMATE = {
    id: 7, estimateNo: 'MAIN/E2627/000007', estimateDate: '2026-12-21', validUntil: '2026-12-21', status: 'OPEN', pieces: 1, piecesSold: 0,
    seller: { name: 'Shree Jewellers', legalName: null, address: '1 MG Road', phone: null }, partyId: null, custName: null, custPhone: null,
    custAddress: null, custStateCode: '24', lines: [], oldGold: [], createdAt: '2026-12-21T10:00:00Z', createdBy: 'Cashier', panNeededAbove: null, bills: [],
    totals: { isInterState: false, taxableTotal: 1000, cgstTotal: 0, sgstTotal: 0, igstTotal: 0, invoiceTotal: 1000, oldGoldTotal: 0, roundOff: 0, netPayable: 1000 },
  } as EstimateDto;
  /** Estimate 7 as a new bill: R1 is still there, R9 is sold, R1's weight changed. */
  const forBill = (over: Partial<EstimateForBill> = {}): EstimateForBill => ({
    id: 7, estimateNo: ESTIMATE.estimateNo, estimateDate: '2026-12-21', validUntil: '2026-12-21', expired: false, oldNet: 2800,
    partyId: null, partyInactive: false, custName: 'Ravi', custPhone: '98765', custAddress: null, custStateCode: '24', custGstin: null,
    lines: [{ tagId: 1, tagNo: 'R1', tagRowVersion: 4, discountAmount: 100 }], leftOut: [], changed: [], oldGold: [], oldGoldTakenOn: null, bills: [], ...over,
  });
  const ALT_Q = ['q', { altKey: true }] as const;
  const page = (selector: string) => document.querySelector(`app-estimate ${selector}`);

  beforeEach(() => {
    api.saveEstimate.mockImplementation(async () => ({ estimate: ESTIMATE, alreadySaved: false }));
    api.estimate.mockImplementation(async () => ESTIMATE);
    api.estimateForBill.mockImplementation(async () => forBill());
  });

  it('Alt+Q saves the pieces without any payment, says so, asks nothing and never saves or posts a bill', async () => {
    const r = await render();
    await r.paidBill();
    await r.press(...ALT_Q);
    const body = api.saveEstimate.mock.calls[0][0];
    expect(body).toMatchObject({
      lines: [{ tagId: 1, tagRowVersion: 1, discountAmount: 0 }], sourceInvoiceId: null, shown: { netPayable: 1000, invoiceTotal: 1000 },
    });
    expect(body.saveKey).toBeTruthy();
    expect(JSON.stringify(body)).not.toMatch(/pa(id|yment)/i);
    expect(r.url()).toBe('/sales/estimate/7');
    expect(page('[data-cf-field="paidNotSaved"]')).not.toBeNull();
    expect(api.save).not.toHaveBeenCalled();
    expect(api.post).not.toHaveBeenCalled();
    expect(discardChanges).not.toHaveBeenCalled();
  });

  it('a payment without its reference stops a bill, not an estimate', async () => {
    const r = await render();
    await r.scan('R1');
    r.bill.payments().addRow({ mode: 'UPI', amount: 1000 });
    await r.settle();
    await r.press('F10');
    expect(api.save).not.toHaveBeenCalled();
    await r.press(...ALT_Q);
    expect(api.saveEstimate).toHaveBeenCalledOnce();
  });

  it('a tag typed in the box is added first; the second Alt+Q saves', async () => {
    const r = await render();
    await r.scan('R1');
    await r.type('R2');
    await r.press(...ALT_Q);
    expect(tagNos(r.bill)).toEqual(['R1', 'R2']);
    expect(api.saveEstimate).not.toHaveBeenCalled();
    await r.press(...ALT_Q);
    expect(api.saveEstimate.mock.calls[0][0].lines).toHaveLength(2);
  });

  it('from a held bill: the bill is named, not saved again', async () => {
    const r = await render();
    await r.scan('R1');
    await r.press('F10');
    await r.scan('R2');
    await r.press(...ALT_Q);
    expect(api.saveEstimate.mock.calls[0][0]).toMatchObject({ sourceInvoiceId: 42 });
    expect(api.save).toHaveBeenCalledOnce();
    expect(stored!.lines).toHaveLength(1);
  });

  it('no answer: the same save with the same key again by itself, then Alt+R; the bill stays locked', async () => {
    api.saveEstimate.mockRejectedValue(LOST);
    const r = await render();
    await r.scan('R1');
    await r.press(...ALT_Q);
    await r.settle();
    expect(api.saveEstimate).toHaveBeenCalledTimes(4);
    expect(r.at('[data-cf-field="unknown"]')).not.toBeNull();
    expect(r.bill.locked()).toBe(true);
    expect(r.bill.hasUnsavedChanges()).toBe(true);
    api.saveEstimate.mockResolvedValue({ estimate: ESTIMATE, alreadySaved: true });
    await r.press('r', { altKey: true });
    expect(new Set(api.saveEstimate.mock.calls.map(([body]) => body.saveKey)).size).toBe(1);
    expect(new Set(api.saveEstimate.mock.calls.map(([body]) => JSON.stringify(body))).size).toBe(1);
    expect(r.url()).toBe('/sales/estimate/7');
  });

  it('a changed price is refused: the server says old and new, the bill is priced again and nothing is saved', async () => {
    api.saveEstimate.mockRejectedValueOnce(refusal(409, 'ESTIMATE_PRICE_CHANGED', undefined, { oldNet: 1000, newNet: 1100 }));
    const r = await render();
    await r.scan('R1');
    price[1] = 1100;
    await r.press(...ALT_Q);
    expect(r.field('notice')).toContain('ESTIMATE_PRICE_CHANGED');
    expect(r.field('netPayable')).toBe('₹ 1,100.00');
    await r.press(...ALT_Q);
    expect(api.saveEstimate.mock.calls[1][0].shown.netPayable).toBe(1100);
  });

  it('a bill from an estimate: its pieces, customer and discount at today\'s price, old and new total; nothing is written', async () => {
    const resolve = vi.spyOn(TestBed.inject(MessageService), 'resolve');
    const r = await render('new?estimate=7');
    expect(api.estimateForBill).toHaveBeenCalledExactlyOnceWith(7);
    expect(tagNos(r.bill)).toEqual(['R1']);
    expect(api.calculate.mock.lastCall![0]).toMatchObject({ custName: 'Ravi', lines: [{ tagId: 1, tagRowVersion: 4, discountAmount: 100 }] });
    expect(r.field('netPayable')).toBe('₹ 900.00');
    expect(resolve).toHaveBeenCalledWith('ESTIMATE_OLD_NEW_TOTAL', { old: '2,800.00', now: '900.00' });
    expect(r.at('[data-cf-field="estimateCheck"]')).toBeNull();
    expect(api.save).not.toHaveBeenCalled();
    await r.press('F10');
    expect(api.save.mock.calls[0][0]).toMatchObject({ estimateId: 7 });
    expect(r.url()).toBe('/sales/bill/42');
  });

  it('names a left-out piece with its bill, marks a changed one, and says what else is different', async () => {
    api.estimateForBill.mockResolvedValue(forBill({
      expired: true, partyInactive: true, oldGoldTakenOn: 'MAIN/2627/000002',
      leftOut: [{ tagNo: 'R9', reason: 'SOLD', invoiceNo: 'MAIN/2627/000001' }, { tagNo: 'R8', reason: 'REMOVED', invoiceNo: null }],
      changed: [{ tagNo: 'R1', changes: ['WEIGHT', 'MAKING'] }],
      bills: [{ id: 3, status: 'POSTED', invoiceNo: 'MAIN/2627/000002', invoiceDate: '2026-12-21', oldGoldTotal: 5 }],
    }));
    const resolve = vi.spyOn(TestBed.inject(MessageService), 'resolve');
    const r = await render('new?estimate=7');
    expect(resolve).toHaveBeenCalledWith('ESTIMATE_LEFT_OUT_SOLD', { tagNo: 'R9', no: 'MAIN/2627/000001' });
    expect(resolve).toHaveBeenCalledWith('ESTIMATE_LEFT_OUT_REMOVED', { tagNo: 'R8', no: null });
    expect(resolve).toHaveBeenCalledWith('ESTIMATE_PIECE_CHANGED', { tagNo: 'R1', what: 'ESTIMATE_CHANGE_WEIGHT, ESTIMATE_CHANGE_MAKING' });
    const said = r.at('[data-cf-field="fromEstimate"]')!.textContent!;
    for (const code of ['ESTIMATE_GOLD_TAKEN', 'ESTIMATE_ALREADY_BILLED', 'ESTIMATE_EXPIRED_ON', 'ESTIMATE_PARTY_INACTIVE']) expect(said).toContain(code);
    expect(r.bill.highlight()).toEqual([keyOf(r.bill, 1)]);
  });

  it('post it, then the next bill: no link, no banner, no ?estimate', async () => {
    const r = await render('new?estimate=7');
    await r.press('F8');
    await r.post();
    expect(api.save.mock.calls[0][0]).toMatchObject({ estimateId: 7 });
    expect(r.field('invoiceNo')).toBe('MAIN/2627/000123');
    expect(r.at('[data-cf-field="fromEstimate"]')).toBeNull();
    await r.press('n', { altKey: true });
    expect(r.url()).toBe('/sales/bill/new');
    await r.scan('R2');
    await r.press('F10');
    expect(api.save.mock.lastCall![0]).toMatchObject({ estimateId: null, lines: [{ tagId: 2 }] });
    expect(api.estimateForBill).toHaveBeenCalledOnce();
  });

  it('Alt+N on a bill from an estimate asks first, then drops the pieces, the link and ?estimate', async () => {
    const r = await render('new?estimate=7');
    discardChanges.mockResolvedValueOnce(false);
    await r.press('n', { altKey: true });
    expect(r.url()).toBe('/sales/bill/new?estimate=7');
    expect(tagNos(r.bill)).toEqual(['R1']);
    discardChanges.mockResolvedValueOnce(true);
    await r.press('n', { altKey: true });
    expect(r.url()).toBe('/sales/bill/new');
    expect(tagNos(r.bill)).toEqual([]);
    expect(r.bill.fromEstimate()).toBeNull();
  });

  it('opening a held bill drops the link', async () => {
    stored = priced({ ...EMPTY, lines: [{ tagId: 2, tagRowVersion: 1, discountAmount: 0 }] }, { id: 17, rowVersion: 1 });
    const r = await render('new?estimate=7');
    discardChanges.mockResolvedValue(true);
    await r.goTo('/sales/bill/17');
    expect(r.url()).toBe('/sales/bill/17');
    expect(r.bill.fromEstimate()).toBeNull();
    expect(tagNos(r.bill)).toEqual(['R2']);
  });

  it('a reload with ?estimate starts the same bill again, with its own key; after Hold the address is the held bill\'s', async () => {
    const r = await render('new?estimate=7');
    await r.press('F10');
    expect(r.url()).toBe('/sales/bill/42');
    // Away and back to the same address makes a new screen, which is all a browser reload leaves too.
    await r.goTo('/elsewhere');
    await r.goTo('/sales/bill/new?estimate=7');
    expect(api.estimateForBill).toHaveBeenCalledTimes(2);
    expect(document.querySelector('[data-cf-field="fromEstimate"]')).not.toBeNull();
    await r.press('F10');
    const [first, again] = api.save.mock.calls.map(([body]) => body);
    expect(again).toMatchObject({ id: null, estimateId: 7, lines: first.lines });
    expect(again.saveKey).not.toBe(first.saveKey);
  });

  it('no answer for the estimate: nothing can be billed until Alt+R opens it; an unknown one gives a blank bill with no link', async () => {
    api.estimateForBill.mockRejectedValueOnce(LOST);
    const r = await render('new?estimate=7');
    expect(r.bill.editable()).toBe(false);
    await r.press('r', { altKey: true });
    expect(tagNos(r.bill)).toEqual(['R1']);
    api.estimateForBill.mockRejectedValueOnce(refusal(404, 'NOT_FOUND'));
    discardChanges.mockResolvedValueOnce(true); // another estimate in the address asks about this bill first
    await r.goTo('/sales/bill/new?estimate=8');
    expect(discardChanges).toHaveBeenCalledOnce();
    expect(r.bill.editable()).toBe(true);
    expect(tagNos(r.bill)).toEqual([]);
    await r.scan('R1');
    await r.press('F10');
    expect(api.save.mock.lastCall![0]).toMatchObject({ estimateId: null });
  });

  it('"Turn into bill" held down opens the bill and never saves or posts anything', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/sales/estimate/7', EstimatePage);
    const settle = async () => { for (let i = 0; i < 4; i++) { await new Promise((r) => setTimeout(r)); await harness.fixture.whenStable(); } };
    await settle();
    // The first press, then the repeats: some with the flag, some without it (a remote desktop).
    for (let i = 0; i < 12; i++) {
      (document.activeElement ?? document.body).dispatchEvent(
        new KeyboardEvent('keydown', { key: 'i', altKey: true, repeat: i % 2 === 1, bubbles: true, cancelable: true }));
      await settle();
    }
    expect(TestBed.inject(Router).url).toBe('/sales/bill/new?estimate=7');
    expect(document.querySelector('app-bill [data-cf-part="confirmPost"]')).toBeNull();
    expect(api.save).not.toHaveBeenCalled();
    expect(api.post).not.toHaveBeenCalled();
    expect(api.saveEstimate).not.toHaveBeenCalled();
  });
});

describe('rest on udhaar (D24)', () => {
  const altU = { altKey: true, code: 'KeyU' } as const;
  const brief = (over: Partial<AccountBrief> = {}): AccountBrief =>
    ({ partyId: 5, balance: 400, creditLimit: 2000, owesSince: '2026-11-01', samePhone: [], ...over });
  /** The customer as a lookup pick writes them. */
  const pick = async (r: Awaited<ReturnType<typeof render>>, id: number | null = 5) => {
    r.bill.customer().set({ partyId: id, partyName: id && 'Meena Shah', custName: id && 'Meena Shah', custPhone: id && '9876543210' }, 'lookup');
    await r.settle();
  };
  /** One piece of 1,000, a customer, nothing paid. */
  const open = async () => {
    const r = await render();
    await r.scan('R1');
    await pick(r);
    return r;
  };

  beforeEach(() => {
    permissions.add(Permission.udhaarGive);
    permissions.add(Permission.udhaarView);
    accounts.brief.mockImplementation(async (partyId) => brief({ partyId }));
  });

  it('Alt+U puts the rest on the account: shown in the totals and the confirm panel, sent with the save, posted on F9 F9', async () => {
    const { bill, press, field, at } = await open();
    expect(field('accountBalance')).toBe('400.00');
    expect(field('accountLimit')).toBe('2,000.00');
    expect(at('[data-cf-field="accountAfter"]')).toBeNull();
    await press('u', altU);
    expect(bill.udhaar()).toBe(true);
    expect(field('accountAfter')).toBe('1,400.00');
    expect(api.calculate.mock.lastCall![0].restOnUdhaar).toBe(true);
    await press('F9');
    expect(field('promptUdhaar')).toContain('BILL_ASK_UDHAAR');
    expect(accounts.brief).toHaveBeenCalledTimes(2); // read again: another counter may have given udhaar meanwhile
    expect(api.save).not.toHaveBeenCalled();
    await press('F9');
    expect(api.save.mock.lastCall![0]).toMatchObject({ partyId: 5, restOnUdhaar: true, payments: [] });
    expect(api.post).toHaveBeenCalledOnce();
  });

  it('once posted it still says "On udhaar": the read-only bill has no picked party, which is not another customer', async () => {
    const { bill, press, post, field } = await open();
    await press('u', altU);
    await post();
    expect(bill.stored()?.status).toBe('POSTED');
    expect(bill.notices()).toEqual([]);
    expect(bill.udhaar()).toBe(true);
    expect(field('dueLabel')).toBe('BILL_ON_UDHAAR');
  });

  it('a voided bill says the rest was taken off, and not in red', async () => {
    store({ ...EMPTY, partyId: 5, lines: [{ tagId: 1, tagRowVersion: 1, discountAmount: 0 }], restOnUdhaar: true });
    posted();
    stored = { ...stored!, status: 'VOID' };
    const { field, at } = await render(42);
    expect(field('dueLabel')).toBe('BILL_WAS_ON_UDHAAR');
    expect(at('.bill-rail__due')).toBeNull();
  });

  it('the status bar says what Alt+U does now', async () => {
    const { bill, press } = await open();
    const label = () => bill.statusKeys().find((k) => k.key === 'Alt+U')?.label;
    expect(label()).toBe('BILL_UDHAAR');
    await press('u', altU);
    expect(label()).toBe('BILL_UDHAAR_TAKE_OFF');
    await press('u', altU);
    expect(label()).toBe('BILL_UDHAAR');
  });

  it('credit that is just enough: the panel says the credit pays, not that nothing is owed "on udhaar"', async () => {
    accounts.brief.mockResolvedValue(brief({ balance: -1000, creditLimit: 0 }));
    const { press, field } = await open();
    await press('u', altU);
    await press('F9');
    expect(field('promptUdhaar')).toContain('BILL_ASK_UDHAAR_CREDIT');
  });

  it('part cash now, the rest on udhaar; F8 pays the rest instead', async () => {
    const { bill, press, field, settle } = await open();
    bill.payments().addRow({ mode: 'CASH', amount: 250 });
    bill.pricer.now();
    await press('u', altU);
    await settle();
    expect(field('due')).toBe('750.00');
    expect(field('accountAfter')).toBe('1,150.00');
    await press('F8');
    expect(bill.totals()!.due).toBeNull();
    await press('F9');
    expect(bill.prompt()).toMatchObject({ udhaar: null });
  });

  it('without Alt+U nothing changes: money still due stops the post, and the hint names the key', async () => {
    const { bill, press } = await open();
    await press('F9');
    expect(bill.prompt()).toBeNull();
    expect(bill.screenMessages()).toHaveLength(2);
    expect(bill.screenMessages()[0]).toContain('BILL_STOP_DUE');
    expect(bill.screenMessages()[1]).toContain('BILL_UDHAAR_HINT');
  });

  it('over the limit: stops before anything is saved', async () => {
    accounts.brief.mockResolvedValue(brief({ balance: 1500 }));
    const { bill, press, field } = await open();
    await press('u', altU);
    expect(field('accountOver')).toBe('500.00');
    await press('F9');
    expect(bill.prompt()).toBeNull();
    expect(bill.screenMessages()[0]).toContain('BILL_STOP_OVER_LIMIT');
    expect(api.save).not.toHaveBeenCalled();
  });

  it('exactly the limit is allowed; the server\'s refusal at the post is shown and the account is read again', async () => {
    accounts.brief.mockResolvedValue(brief({ balance: 1000 }));
    api.post.mockRejectedValue(refusal(422, 'UDHAAR_OVER_LIMIT', 'payments'));
    const { bill, press, post, field } = await open();
    await press('u', altU);
    await post();
    expect(api.post).toHaveBeenCalledOnce();
    expect(bill.screenMessages()).toEqual(['UDHAAR_OVER_LIMIT']);
    expect(accounts.brief).toHaveBeenCalledTimes(3);
    expect(field('status')).toContain('BILL_STATUS_HELD');
  });

  it('a walk-in: Alt+U says to pick a customer and puts the cursor there', async () => {
    const { bill, scan, press } = await render();
    await scan('R1');
    await press('u', altU);
    expect(bill.udhaar()).toBe(false);
    expect(bill.screenMessages()[0]).toContain('UDHAAR_NEEDS_PARTY');
    expect(document.activeElement?.closest('[data-cf-field]')?.getAttribute('data-cf-field')).toBe('partyId');
    expect(accounts.brief).not.toHaveBeenCalled();
  });

  it('another customer, or none, switches it off: nobody gets a stranger\'s udhaar', async () => {
    const r = await open();
    await r.press('u', altU);
    await pick(r, 6);
    expect(r.bill.udhaar()).toBe(false);
    expect(r.bill.notices()[0]).toContain('BILL_UDHAAR_OFF');
    expect(accounts.brief).toHaveBeenLastCalledWith(6);
    await r.press('u', altU);
    await pick(r, null);
    expect(r.bill.udhaar()).toBe(false);
    expect(api.calculate.mock.lastCall![0].restOnUdhaar).toBe(false);
  });

  it('another record with the same phone: warned with what it owes, only while udhaar is given, and never stopped', async () => {
    accounts.brief.mockResolvedValue(brief({ samePhone: [{ name: 'M. Shah', partyCode: 'P009', balance: 900 }] }));
    const { bill, press } = await open();
    expect(bill.warnings()).toEqual([]);
    await press('u', altU);
    expect(bill.warnings()).toHaveLength(1);
    expect(bill.warnings()[0]).toContain('UDHAAR_SAME_PHONE');
    await press('F9');
    expect(bill.prompt()).not.toBeNull();
  });

  it('an account that can\'t be read stops nothing: the server checks the limit', async () => {
    accounts.brief.mockRejectedValue(LOST);
    const { bill, press, post, at } = await open();
    expect(at('[data-cf-field="accountUnknown"]')).not.toBeNull();
    await press('u', altU);
    await post();
    expect(api.post).toHaveBeenCalledOnce();
    expect(bill.stored()?.status).toBe('POSTED');
  });

  it('a lost answer to the save: the same save again, and the stored bill is ours only with the same flag', async () => {
    api.save.mockImplementationOnce(arrivesButLost);
    const { press, post, bill } = await open();
    await press('u', altU);
    await post();
    const [first, again] = api.save.mock.calls.map((c) => c[0]);
    expect(again).toEqual(first);
    expect(first.restOnUdhaar).toBe(true);
    expect(api.post).toHaveBeenCalledOnce();
    expect(bill.stored()?.status).toBe('POSTED');
  });

  it('a held bill keeps it, and opening it is not a change', async () => {
    store({ ...EMPTY, partyId: 5, lines: [{ tagId: 1, tagRowVersion: 1, discountAmount: 0 }], restOnUdhaar: true });
    const { bill, field } = await render(42);
    expect(bill.udhaar()).toBe(true);
    expect(bill.hasUnsavedChanges()).toBe(false);
    expect(field('accountAfter')).toBe('1,400.00');
  });

  it('without udhaar.give there is no key and no button', async () => {
    permissions.delete(Permission.udhaarGive);
    const { bill, press, at } = await open();
    expect(at('[data-cf-action="udhaar"]')).toBeNull();
    await press('u', altU);
    expect(bill.udhaar()).toBe(false);
  });

  it('voiding it says what becomes of the account; a fully paid bill asks nothing', async () => {
    permissions.add(Permission.salesVoid);
    store({ ...EMPTY, partyId: 5, lines: [{ tagId: 1, tagRowVersion: 1, discountAmount: 0 }], restOnUdhaar: true });
    posted();
    api.onAccount.mockResolvedValue({ rest: 1000, received: 600, due: 400, balance: 400, balanceAfterVoid: -600, asOf: '2026-12-25' });
    const { press, field } = await render(42);
    expect(accounts.brief).not.toHaveBeenCalled();
    await press('F4');
    expect(field('voidAccount')).toContain('VOID_UDHAAR_RECEIVED');
    expect(field('voidAccount')).toContain('VOID_UDHAAR_CREDIT');
  });
});

const EMPTY: InvoiceRequest = {
  id: null, rowVersion: null, partyId: null, custName: null, custPhone: null, custAddress: null, custStateCode: null, lines: [], oldGold: [], payments: [], restOnUdhaar: false,
};
