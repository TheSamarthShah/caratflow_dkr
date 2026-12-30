import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal, Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { CfConfirm } from '@cf/ui/templates';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../cf-ui.providers';
import { SessionService } from '../../core/auth/session.service';
import { MessageService } from '../../core/services/message.service';
import { SupplierMoneyBack } from './money-back/money-back';
import { PurchaseApi, ReturnLineInput, ReturnPreview, ReturnSupplier, SupplierReturn, SupplierReturnRequest } from './purchase-api';
import { SupplierReturnEntry } from './return-entry/return-entry';
import { SupplierReturnView } from './return-view/return-view';

type Row = Record<string, unknown>;
const piece = (n: number, more: Row = {}) => ({
  tagId: n, rowVersion: 1, tagNo: `RG0000${n}`, huids: `AB12C${n}`, categoryName: 'Ring', purityCode: '22K', supplierId: 9, supplierName: 'Shree Gold',
  billId: 4, billNo: 'MAIN/P2627/000004', supplierBillNo: 'A-12', ...more,
});
const SUPPLIER: ReturnSupplier = {
  supplierId: 9, name: 'Shree Gold', isActive: true, hasGstin: true,
  lines: [
    { billLineId: 40, billId: 3, billNo: 'P3', supplierBillNo: 'A-10', supplierBillDate: '2026-12-01', lineNo: 1, categoryName: 'Chain', purityCode: '22K', piecesLeft: 2, closed: true },
    { billLineId: 41, billId: 4, billNo: 'P4', supplierBillNo: 'A-12', supplierBillDate: '2026-12-02', lineNo: 2, categoryName: 'Ring', purityCode: '22K', piecesLeft: 3, closed: false },
  ],
};
const LOST = { success: false, data: null, traceId: 't', timestamp: '', status: 0, messages: [] };
const refusal = (status: number, ...codes: [string, string?][]) =>
  ({ ...LOST, status, messages: codes.map(([code, field]) => ({ code, field, text: code, displayType: 'INLINE', severity: 'ERROR' })) });
const RETURN: SupplierReturn = {
  id: 70, returnNo: 'MAIN/G2627/000001', day: '2026-12-28', supplierId: 9, supplierName: 'Shree Gold', supplierGstin: '24X', supplierPhone: null, supplierAddress: 'Zaveri Bazaar',
  pieces: 1, missingPieces: 1, grossWt: 9.95, goodsAmount: 10000, gstAmount: 300, totalAmount: 10300, loss: 206, note: null, correctsId: null, correctsNo: null, correctedById: null, correctedByNo: null,
  lines: [
    {
      lineNo: 1, kind: 'TAG', tagId: 1, tagNo: 'RG00001', huids: 'AB12C1', billLineId: 41, billId: 4, billNo: 'P4', supplierBillNo: 'A-12', supplierBillDate: '2026-12-02', categoryName: 'Ring',
      purityCode: '22K', pieces: 1, grossWt: 9.95, stoneWt: 0, netWt: 9.95, expectedGrossWt: 10, weightDiffers: true, shareGoods: 5200, shareGst: 156, goodsAmount: 5000, gstAmount: 150, reason: 'stone lost',
    },
    {
      lineNo: 2, kind: 'MISSING', tagId: null, tagNo: null, huids: null, billLineId: 41, billId: 4, billNo: 'P4', supplierBillNo: 'A-12', supplierBillDate: '2026-12-02', categoryName: 'Ring',
      purityCode: '22K', pieces: 1, grossWt: 10, stoneWt: 0, netWt: 10, expectedGrossWt: null, weightDiffers: false, shareGoods: 5000, shareGst: 150, goodsAmount: 5000, gstAmount: 150, reason: 'not in the parcel',
    },
  ],
  isConfirmation: false, waits: true, waitingDays: 3, creditNotes: [], seller: { name: 'Shree Jewellers', legalName: null, address: '1 MG Road', phone: null, gstin: '24Y' },
  createdAt: '2026-12-28T06:30:00Z', createdBy: 'Ravi', copies: 0,
};

/** The server's part, as simply as it can be: every piece is worth 1,000.00 + 30.00 GST and its tag says 10 g. */
function figures(lines: ReturnLineInput[]): ReturnPreview {
  const problems: ReturnPreview['problems'] = [];
  const done = lines.map((l, i) => {
    const [shareGoods, shareGst] = [1000 * l.pieces, 30 * l.pieces];
    const goodsAmount = l.goodsAmount === null ? shareGoods : Number(l.goodsAmount);
    const mostGst = goodsAmount * 0.03;
    const gstAmount = l.gstAmount === null ? mostGst : Number(l.gstAmount);
    const grossWt = l.kind === 'MISSING' ? 10 * l.pieces : l.grossWt === null ? null : Number(l.grossWt);
    const weightDiffers = grossWt !== null && Math.abs(grossWt - 10 * l.pieces) > 0.01 * l.pieces;
    const needsReason = l.kind === 'MISSING' || weightDiffers || goodsAmount !== shareGoods;
    if (grossWt === null) problems.push({ messageCode: 'FIELD_REQUIRED', parameters: null, field: `lines[${i}].grossWt` });
    if (goodsAmount > shareGoods) problems.push({ messageCode: 'RETURN_ABOVE_SHARE', parameters: { most: shareGoods }, field: `lines[${i}].goodsAmount` });
    if (needsReason && !l.reason) problems.push({ messageCode: 'SUPPLIER_RETURN_REASON', parameters: null, field: `lines[${i}].reason` });
    return { shareGoods, shareGst, mostGst, goodsAmount, gstAmount, grossWt, expectedGrossWt: grossWt === null ? null : 10 * l.pieces, weightDiffers, needsReason };
  });
  const sum = (f: (l: (typeof done)[number], i: number) => number) => done.reduce((s, l, i) => s + f(l, i), 0);
  const [goodsAmount, gstAmount] = [sum((l) => l.goodsAmount), sum((l) => l.gstAmount)];
  return {
    lines: done, pieces: sum((_, i) => (lines[i].kind === 'MISSING' ? 0 : lines[i].pieces)), missingPieces: sum((_, i) => (lines[i].kind === 'MISSING' ? lines[i].pieces : 0)),
    grossWt: sum((l, i) => (lines[i].kind === 'MISSING' ? 0 : l.grossWt ?? 0)), goodsAmount, gstAmount, totalAmount: goodsAmount + gstAmount,
    loss: sum((l) => l.shareGoods + l.shareGst) - goodsAmount - gstAmount, problems,
  };
}

const api = {
  returnTag: vi.fn(), returnSupplier: vi.fn(), previewReturn: vi.fn(), saveReturn: vi.fn(), goodsReturn: vi.fn(), takeReturnBack: vi.fn(), printReturn: vi.fn(),
  enterCreditNote: vi.fn(), withdrawCreditNote: vi.fn(), account: vi.fn(), saveMoneyBack: vi.fn(),
};
const confirm = { ask: vi.fn(), discardChanges: vi.fn() };
let navigate: ReturnType<typeof vi.spyOn>;
let denied: string[];

beforeEach(() => {
  denied = [];
  for (const f of [...Object.values(api), ...Object.values(confirm)]) f.mockReset();
  api.returnTag.mockImplementation(async (no: string) => piece(Number(no.slice(-1))));
  api.returnSupplier.mockResolvedValue(SUPPLIER);
  api.previewReturn.mockImplementation(async (b: { lines: ReturnLineInput[] }) => figures(b.lines));
  api.saveReturn.mockResolvedValue({ return: RETURN, alreadySaved: false, different: false });
  api.goodsReturn.mockResolvedValue(RETURN);
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]), { provide: PurchaseApi, useValue: api }, { provide: CfConfirm, useValue: confirm },
      { provide: SessionService, useValue: { can: (p: string) => !denied.includes(p), session: signal({ branchName: 'Main' }), accessToken: signal(null) } },
    ],
  });
  navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const messages = TestBed.inject(MessageService);
  const show = (code: string, params?: Row) => (params ? `${code}(${Object.values(params).join('|')})` : code);
  const resolve = messages.resolve.bind(messages);
  vi.spyOn(messages, 'resolve').mockImplementation((code, params, field) => ({ ...resolve(code, params, field), text: show(code, params) }));
  vi.spyOn(messages, 'resolveEnglish').mockImplementation(show);
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 8; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
const plain = (e: Element | null) => e?.textContent?.replace(/\s+/g, ' ').trim().replace(/^(info|warning|error) ?/, '');
async function open<T>(type: Type<T>, inputs: Row = {}) {
  const fixture = TestBed.createComponent(type);
  for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
  document.body.appendChild(fixture.nativeElement);
  await settle(fixture);
  const registry = TestBed.inject(ScreenActionRegistry);
  const root = fixture.nativeElement as HTMLElement;
  return {
    page: fixture.componentInstance, root, settle: () => settle(fixture),
    run: async (id: string) => { await registry.run(id); await settle(fixture); },
    enabled: (id: string) => !!registry.actions().find((a) => a.id === id)?.enabled(),
    text: (field: string) => plain(root.querySelector(`[data-cf-field="${field}"]`)),
    texts: (field: string) => [...root.querySelectorAll(`[data-cf-field="${field}"]`)].map((e) => plain(e)!),
  };
}
interface Grid { rows(): Row[]; keyOf(r: object): number; setCell(k: number, f: string, v: unknown): void }
async function openReturn(inputs: Row = {}) {
  const s = await open(SupplierReturnEntry, inputs);
  const grid = () => (s.page as unknown as { grid: () => Grid }).grid();
  const box = s.root.querySelector<HTMLInputElement>('#return-scan')!;
  const paint = async () => { await new Promise((r) => setTimeout(r, 230)); await s.settle(); }; // the wait before the shares are asked for
  return {
    ...s, box, rows: () => grid().rows(), paint,
    type: (text: string) => { box.value = text; },
    scan: async (text: string) => { box.value = text; box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' })); await s.settle(); },
    cell: async (at: number, field: string, value: unknown) => { grid().setCell(grid().keyOf(grid().rows()[at]), field, value); await paint(); },
    line: async (at: number) => { s.page.addLine(s.page.lineRows()[at] as Row); await s.settle(); },
  };
}
const sent = (call = 0) => api.saveReturn.mock.calls[call][0] as SupplierReturnRequest;
const f9 = (type: 'keydown' | 'keyup', repeat = false) => document.dispatchEvent(new KeyboardEvent(type, { key: 'F9', repeat, bubbles: true, cancelable: true }));

describe('SupplierReturnEntry (D27 step 3)', () => {
  it('the first scan says whose return it is; the scans after it are asked for that supplier, in order', async () => {
    const s = await openReturn();
    await s.scan('RG00001');
    expect(s.page.value()['supplierId']).toBe(9);
    await s.scan('RG00002');
    expect(api.returnTag.mock.calls).toEqual([['RG00001', null], ['RG00002', 9]]);
    expect(s.rows().map((r) => r['tagId'])).toEqual([1, 2]);
    expect(String(s.rows()[0]['what'])).toContain('RG00001');
    expect(s.box.value).toBe('');
  });

  it('a refused tag says why, one already in the list too, and neither adds a row', async () => {
    const s = await openReturn();
    await s.scan('RG00001');
    api.returnTag.mockRejectedValueOnce(refusal(422, ['RETURN_TAG_SOLD', 'tagNo']));
    await s.scan('RG00007');
    expect(s.text('return.refused')).toBe('RETURN_TAG_SOLD');
    await s.scan('RG00001');
    expect(s.text('return.refused')).toBe('RETURN_TAG_TWICE(RG00001)');
    expect(s.rows()).toHaveLength(1);
  });

  it('without an answer the scan waits, and Alt+R sends it again', async () => {
    api.returnTag.mockRejectedValueOnce(LOST);
    const s = await openReturn();
    await s.scan('RG00001');
    expect(s.text('return.scansWait')).toContain('RETURN_SCANS_WAIT(1)');
    expect(s.rows()).toHaveLength(0);
    await s.run('retry');
    expect(s.rows()).toHaveLength(1);
  });

  it('a tag typed without Enter is never lost: leaving the box takes it, and so does F9', async () => {
    const s = await openReturn();
    vi.spyOn(document, 'hasFocus').mockReturnValue(true);
    s.type('RG00001');
    s.box.dispatchEvent(new FocusEvent('blur'));
    await s.settle();
    expect(s.rows()).toHaveLength(1);
    await s.cell(0, 'grossWt', 10);
    s.type('RG00002');
    await s.run('saveReturn');
    expect(s.rows()).toHaveLength(2);
    expect(s.page.prompt()).toBeNull(); // the second one has no weight yet
    expect(s.text('return.problem')).toContain('RETURN_WEIGHED – FIELD_REQUIRED');
  });

  it('the weight of the tag is shown only after a weight was typed', async () => {
    const s = await openReturn();
    await s.scan('RG00001');
    await s.paint();
    expect([s.rows()[0]['expected'], s.rows()[0]['difference']]).toEqual([null, null]);
    await s.cell(0, 'grossWt', 9.95);
    expect([s.rows()[0]['expected'], s.rows()[0]['difference']]).toEqual([10, -0.05]);
  });

  it('F9 shows pieces, weight and amount in words, a second F9 saves what was shown with its shares', async () => {
    const s = await openReturn();
    await s.scan('RG00001');
    await s.cell(0, 'grossWt', 10);
    expect([s.rows()[0]['goodsAmount'], s.rows()[0]['gstAmount']]).toEqual([1000, 30]);
    await s.run('saveReturn');
    expect(api.saveReturn).not.toHaveBeenCalled();
    expect(s.text('return.ask')).toBe('RETURN_ASK(1|10.000|1,030.00|Shree Gold)');
    expect(s.text('return.askWords')).toBe('Rupees One Thousand Thirty Only');
    await s.run('confirmReturn');
    expect(sent()).toMatchObject({
      supplierId: 9, note: null,
      lines: [{ kind: 'TAG', tagId: 1, rowVersion: 1, pieces: 1, grossWt: '10.000', goodsAmount: '1000.00', gstAmount: '30.00', shareGoods: '1000.00', shareGst: '30.00', reason: null }],
    });
    expect(navigate).toHaveBeenCalledWith(['/purchases/returns', 70], expect.objectContaining({ replaceUrl: true }));
    expect(s.page.hasUnsavedChanges()).toBe(false);
  });

  it('a held F9 never saves, nor does Enter: only a fresh F9', async () => {
    const s = await openReturn();
    await s.scan('RG00001');
    await s.cell(0, 'grossWt', 10);
    f9('keydown');
    await s.settle();
    expect(s.page.prompt()).not.toBeNull();
    f9('keydown', true);
    f9('keydown'); // a key whose repeats carry no flag
    s.root.querySelector('[data-cf-part="confirmReturn"]')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    await s.settle();
    expect(api.saveReturn).not.toHaveBeenCalled();
    f9('keyup');
    f9('keydown');
    await s.settle();
    expect(api.saveReturn).toHaveBeenCalledTimes(1);
  });

  it('less than the share needs a reason, the loss is shown, and the typed amount stays when the weight changes', async () => {
    const s = await openReturn();
    await s.scan('RG00001');
    await s.cell(0, 'grossWt', 10);
    await s.cell(0, 'goodsAmount', 900);
    expect(s.rows()[0]['gstAmount']).toBe(27); // follows the agreed amount
    expect(s.text('return.loss')).toBe('RETURN_LOSS(103.00)');
    await s.run('saveReturn');
    expect(s.page.prompt()).toBeNull();
    expect(s.text('return.problem')).toContain('PURCHASE_REASON – SUPPLIER_RETURN_REASON');
    await s.cell(0, 'reason', 'old stock');
    await s.cell(0, 'grossWt', 10.005);
    expect(s.rows()[0]['goodsAmount']).toBe(900);
    await s.run('saveReturn');
    expect(s.texts('return.askWarning')).toEqual(['RETURN_LOSS(103.00)']);
    await s.run('confirmReturn');
    expect(sent().lines[0]).toMatchObject({ goodsAmount: '900.00', gstAmount: '27.00', shareGoods: '1000.00', shareGst: '30.00', reason: 'old stock' });
  });

  it('more than the share is refused at its cell', async () => {
    const s = await openReturn();
    await s.scan('RG00001');
    await s.cell(0, 'grossWt', 10);
    await s.cell(0, 'goodsAmount', 1001);
    expect(s.text('return.problem')).toContain('RETURN_GOODS – RETURN_ABOVE_SHARE(1000)');
    await s.run('saveReturn');
    expect(s.page.prompt()).toBeNull();
  });

  it('a lost answer: everything is locked, Alt+R sends the very same body, and leaving asks', async () => {
    api.saveReturn.mockRejectedValueOnce(LOST);
    const s = await openReturn();
    await s.scan('RG00001');
    await s.cell(0, 'grossWt', 10);
    await s.run('saveReturn');
    await s.run('confirmReturn');
    expect(s.text('return.unknown')).toContain('RETURN_UNKNOWN');
    expect([s.enabled('saveReturn'), s.enabled('retry')]).toEqual([false, true]);
    confirm.ask.mockResolvedValue(false);
    expect(await s.page.mayLeave()).toBe(false);
    await s.run('retry');
    expect(sent(1)).toEqual(sent(0));
    expect(navigate).toHaveBeenCalled();
  });

  it('a share that moved meanwhile: nothing is saved, the server says it and the figures are read again', async () => {
    api.saveReturn.mockRejectedValueOnce(refusal(409, ['SUPPLIER_SHARE_CHANGED']));
    const s = await openReturn();
    await s.scan('RG00001');
    await s.cell(0, 'grossWt', 10);
    await s.run('saveReturn');
    const asked = api.previewReturn.mock.calls.length;
    await s.run('confirmReturn');
    expect(s.text('return.error')).toContain('SUPPLIER_SHARE_CHANGED');
    expect(api.previewReturn.mock.calls.length).toBeGreaterThan(asked);
    expect(s.enabled('saveReturn')).toBe(true);
  });

  it('from a bill: its line comes first; Enter takes all pieces, once more adds nothing until the first row leaves some over', async () => {
    const s = await openReturn({ supplier: '9', bill: '4' });
    expect(s.page.lineRows().map((r) => r['billLineId'])).toEqual([41, 40]);
    await s.line(0);
    expect(s.rows()[0]).toMatchObject({ billLineId: 41, pieces: 3, missing: false });
    await s.line(0);
    expect(s.text('return.refused')).toBe('RETURN_LINE_TWICE(2. Ring 22K)');
    await s.cell(0, 'pieces', 2);
    await s.line(0); // two go back, the third never came
    expect(s.rows()[1]).toMatchObject({ billLineId: 41, pieces: 1, missing: true });
    await s.cell(0, 'grossWt', 20);
    await s.cell(1, 'reason', 'not in the parcel');
    await s.run('saveReturn');
    expect(s.texts('return.askLine')).toContain('RETURN_ASK_MISSING(1)');
    await s.run('confirmReturn');
    expect(sent().lines.map((l) => [l.kind, l.pieces, l.grossWt])).toEqual([['UNTAGGED', 2, '20.000'], ['MISSING', 1, null]]);
  });
});

describe('SupplierReturnView (D27 step 3)', () => {
  it('the paper: no credit note, the weighed weight beside the tag, claims apart, and the supplier signs only for what was sent', async () => {
    const s = await open(SupplierReturnView, { id: '70' });
    expect(s.text('return.title')).toBe('PRINT_RETURN');
    expect(s.text('return.notCreditNote')).toBe('PRINT_RETURN_NO_CREDIT_NOTE');
    expect(s.text('return.lines')).toContain('9.950');
    expect(s.text('return.expected')).toBe('PRINT_RETURN_TAG_SAYS(10.000)');
    expect(s.text('return.missingLines')).not.toContain('RG00001');
    expect(s.text('return.sign')).toBe('PRINT_RETURN_RECEIVED(1|9.950)PRINT_SUPPLIER_SIGNATURE');
    // What the shop loses and why is not the supplier's business.
    expect(s.root.querySelector('[data-cf-part="returnPaper"]')!.textContent).not.toMatch(/RETURN_LOSS|stone lost/);
    expect(s.text('return.loss')).toBe('RETURN_LOSS(206.00)');
  });

  it('the credit note is typed, never filled in; a difference is shown, and with it the return cannot be taken back', async () => {
    const s = await open(SupplierReturnView, { id: '70' });
    expect(s.text('return.waits')).toBe('RETURN_WAITS(3)');
    await s.run('note');
    expect(s.page.typed()['taxableAmount'] ?? null).toBeNull();
    (s.page as unknown as { form: () => { set(p: Row): void } }).form().set({ noteNo: 'CN-1', noteDate: '2026-12-28', taxableAmount: 9900, gstAmount: 297 });
    await s.settle();
    api.enterCreditNote.mockResolvedValue({
      ...RETURN, waits: false,
      creditNotes: [{ id: 1, isConfirmation: false, noteNo: 'CN-1', noteDate: '2026-12-28', taxableAmount: 9900, gstAmount: 297, enteredOn: '2026-12-28', enteredBy: 'Ravi', alsoOn: 'MAIN/G2627/000002', withdrawnOn: null, withdrawnBy: null, withdrawReason: null }],
    });
    await s.run('sendChange');
    expect(api.enterCreditNote).toHaveBeenCalledWith(70, { noteNo: 'CN-1', noteDate: '2026-12-28', taxableAmount: '9900.00', gstAmount: '297.00' });
    expect(s.text('return.noteDiffers')).toContain('10,197.00');
    expect(s.text('return.noteAlsoOn')).toContain('MAIN/G2627/000002');
    expect([s.enabled('takeBack'), s.page.canWithdraw()]).toEqual([false, true]);
  });

  it('AUDITOR only looks', async () => {
    denied = ['purchase.return'];
    const s = await open(SupplierReturnView, { id: '70' });
    expect(['print', 'note', 'takeBack', 'nextReturn'].map(s.enabled)).toEqual([false, false, false, false]);
    expect(s.text('return.no')).toBe(RETURN.returnNo);
  });
});

describe('SupplierMoneyBack (D27 step 3)', () => {
  it('never more than the supplier holds; F9 asks and F9 saves', async () => {
    api.account.mockResolvedValue({ supplierId: 9, name: 'Shree Gold', isActive: true, balance: -500 });
    api.saveMoneyBack.mockResolvedValue({ moneyBack: { id: 3, moneyBackNo: 'MAIN/W2627/000001' }, alreadySaved: false, different: false });
    const s = await open(SupplierMoneyBack, { supplier: '9' });
    const form = (s.page as unknown as { form: () => { set(p: Row): void } }).form();
    form.set({ amount: 500.01, mode: 'CASH' });
    await s.settle();
    await s.run('saveMoneyBack');
    expect(s.root.textContent).toContain('MONEY_BACK_TOO_MUCH(500.00)');
    form.set({ amount: 500 });
    await s.settle();
    await s.run('saveMoneyBack');
    expect(s.text('moneyBack.askLine')).toBe('SUPPLIER_AFTER(SUPPLIER_EVEN)');
    await s.run('confirmMoneyBack');
    expect(api.saveMoneyBack.mock.calls[0][0]).toMatchObject({ supplierId: 9, mode: 'CASH', amount: '500.00', reference: null });
  });
});
