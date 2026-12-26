import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal, Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router, withComponentInputBinding } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../cf-ui.providers';
import { SessionService } from '../../core/auth/session.service';
import { CfConfirm } from '@cf/ui/templates';
import { OldGoldBatchPage } from './batch/batch';
import { OldGoldBatches } from './batches/batches';
import { OldGoldBook } from './book/book';
import {
  OldGoldApi, OldGoldBatch, OldGoldCheck, OldGoldCheckRequest, OldGoldLot, OldGoldResultRequest, OldGoldSafeLot, OldGoldSendRequest, OldGoldWaiting,
} from './old-gold-api';
import { OldGoldSend } from './send/send';
import { OldGoldWeigh } from './weigh/weigh';

const waiting = (over: Partial<OldGoldWaiting> = {}): OldGoldWaiting =>
  ({ id: 1, lotNo: 'MAIN/2627/000123-1', metalType: 'GOLD', takenOn: '2026-12-26', takenBy: 'Meena', mine: false, missing: false, ...over });
const LOT: OldGoldLot = {
  id: 1, lotNo: 'MAIN/2627/000123-1', invoiceId: 7, takenOn: '2026-12-26', takenBy: 'Meena', description: 'Old chain', metalType: 'GOLD',
  grossWt: 10.5, lessWt: 0.25, netWt: 10.25, touchPercent: 91.6, fineWt: 9.389, amount: 122995.9, place: 'SAFE', checks: 1, checkedBy: 'Ravi',
  fineDiffWt: -1.701, diffAmount: -22283.1, firstDiffAmount: null, reasonMissing: true, samePerson: false,
  fromBatchId: null, sentBatchId: null, useReason: null,
};
const safeLot = (over: Partial<OldGoldSafeLot> = {}): OldGoldSafeLot =>
  ({ id: 1, lotNo: 'MAIN/2627/000123-1', metalType: 'GOLD', takenOn: '2026-12-01', description: 'Old chain', bar: false, grossWt: 10.5, fineWt: 9.389, amount: 122995.9, ...over });
const BATCH: OldGoldBatch = {
  id: 4, batchNo: 'MAIN/OG/0001', partyName: 'Shree Refinery', metalType: 'GOLD', sentOn: '2026-12-20', sentBy: 'Ravi', paperNo: 'CH-7', note: null,
  packets: 1, grossWt: 10.5, fineWt: 9.389, amount: 122995.9, outcome: null, doneOn: null, doneBy: null, barWt: null, touchPercent: null, fineBackWt: null,
  lossWt: null, lossPercent: null, charges: null, saleAmount: null, resultPaperNo: null, resultNote: null, barNo: null,
};
const MELTED: OldGoldBatch = {
  ...BATCH, outcome: 'MELTED', doneOn: '2026-12-26', doneBy: 'Ravi', barWt: 9.3, touchPercent: 99.5, fineBackWt: 9.254, lossWt: 0.135, lossPercent: 1.44, charges: 0,
  barNo: 'MAIN/OG/0001-BAR',
};
const LOTS = [{ lotId: 1, lotNo: 'MAIN/2627/000123-1', takenOn: '2026-12-01', grossWt: 10.5, fineWt: 9.389, amount: 122995.9 }];
const CHECK: OldGoldCheck = {
  id: 5, checkNo: 1, found: true, grossWt: 10.5, lessWt: 0.25, netWt: 10.25, touchPercent: 75, fineWt: 7.688, grossDiffWt: 0, fineDiffWt: -1.701,
  diffAmount: -22283.1, limitAmount: 500, needsReason: true, samePerson: false, checkedAt: '2026-12-26T12:00:00Z', checkedBy: 'Ravi', reason: null,
};
/** A failed call as the interceptor hands it on. */
const refusal = (status: number, code?: string) => ({
  success: false, data: null, traceId: 't', timestamp: '', status,
  messages: code ? [{ code, text: code, title: null, severity: 'ERROR', displayType: 'DIALOG', field: null }] : [],
});

const api = { waiting: vi.fn(), check: vi.fn(), reason: vi.fn(), list: vi.fn(), get: vi.fn(), safe: vi.fn(), send: vi.fn(), batches: vi.fn(), batch: vi.fn(), finish: vi.fn(), use: vi.fn() };
const confirm = { ask: vi.fn(), discardChanges: vi.fn() };
/** Rights the signed-in user does not have. */
let denied: string[] = [];
let role = 'CASHIER';

beforeEach(() => {
  role = 'CASHIER';
  denied = [];
  for (const f of [...Object.values(api), ...Object.values(confirm)]) f.mockReset();
  confirm.ask.mockResolvedValue(true);
  confirm.discardChanges.mockResolvedValue(false);
  api.safe.mockResolvedValue({ today: '2026-12-26', youngDays: 7, lots: [safeLot(), safeLot({ id: 2, lotNo: 'B-1', takenOn: '2026-12-24', grossWt: 1, fineWt: 0.1, amount: 0.1 }), safeLot({ id: 3, lotNo: 'S-1', metalType: 'SILVER' })] });
  api.send.mockResolvedValue({ detail: { batch: BATCH, lots: LOTS }, alreadySaved: false });
  api.batches.mockResolvedValue({ today: '2026-12-26', batches: [BATCH], receivers: [{ name: 'Shree Refinery', batches: 3, expectedWt: 30, backWt: 29.4, lossWt: 0.6, lossPercent: 2 }] });
  api.batch.mockResolvedValue({ batch: BATCH, lots: LOTS });
  api.finish.mockResolvedValue({ detail: { batch: MELTED, lots: LOTS }, alreadySaved: false });
  api.waiting.mockResolvedValue([waiting(), waiting({ id: 2, lotNo: 'MAIN/2627/000124-1', mine: true })]);
  api.check.mockResolvedValue({ lot: LOT, check: CHECK, alreadySaved: false });
  api.reason.mockImplementation((_id: number, reason: string) => Promise.resolve({ ...CHECK, reason }));
  api.list.mockResolvedValue({ lots: [LOT], people: [{ name: 'Meena', packets: 3, amount: 200000, open: 1, diffAmount: -22283.1 }] });
  api.get.mockResolvedValue({ lot: LOT, checks: [CHECK], moves: [{ fromPlace: null, toPlace: 'COUNTER', movedAt: '2026-12-26T06:00:00Z', movedBy: 'Meena' }] });
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([], withComponentInputBinding()), { provide: OldGoldApi, useValue: api },
      { provide: CfConfirm, useValue: confirm },
      { provide: SessionService, useValue: { signedIn: () => true, can: (p: string) => !denied.includes(p), session: () => ({ branchName: 'Main', role }), accessToken: signal(null) } },
    ],
  });
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
async function open<T>(type: Type<T>, inputs: Record<string, unknown> = {}) {
  const fixture = TestBed.createComponent(type);
  for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
  await settle(fixture);
  const registry = TestBed.inject(ScreenActionRegistry);
  const root = fixture.nativeElement as HTMLElement;
  return {
    page: fixture.componentInstance, root, settle: () => settle(fixture),
    run: async (id: string) => { await registry.run(id); await settle(fixture); },
    enabled: (id: string) => !!registry.actions().find((a) => a.id === id)?.enabled(),
    text: (field: string) => root.querySelector(`[data-cf-field="${field}"]`)?.textContent?.replace(/\s+/g, ' ').trim(),
  };
}
async function weighing() {
  const s = await open(OldGoldWeigh);
  s.page.pick({ id: 1 });
  await s.settle();
  s.page.value.set({ grossWt: 10.5, lessWt: 0.25, touchPercent: 75 });
  await s.settle();
  return s;
}

describe('OldGoldWeigh: the blind second weighing (D22)', () => {
  it('has nothing of the bill before the answer, asks first, and sends only what was found', async () => {
    const s = await weighing();
    await s.run('save');
    expect(s.page.prompt()).not.toBeNull();
    expect(api.check).not.toHaveBeenCalled(); // the first F9 only asks
    for (const secret of ['91.6', '9.389', '1,22,995', 'Old chain']) expect(s.root.textContent).not.toContain(secret);

    await s.run('confirmWeigh');
    const body = api.check.mock.calls[0][0] as OldGoldCheckRequest;
    expect(body).toEqual({ checkKey: expect.stringMatching(/^[0-9a-f-]{36}$/), lotId: 1, found: true, grossWt: '10.500', lessWt: '0.250', touchPercent: '75.000' });
    expect(s.text('oldGold.difference')).toBeDefined();
    expect(s.page.compared()).toMatchObject({ amount: '-₹22,283.10', short: true });
  });

  it('a large difference needs a reason before the next packet', async () => {
    const s = await weighing();
    await s.run('save');
    await s.run('confirmWeigh');
    await s.run('save'); // no reason typed: refused at the field
    expect(api.reason).not.toHaveBeenCalled();
    s.page.reasonValue.set({ reason: '  Machine says 75 ' });
    await s.settle();
    await s.run('save');
    expect(api.reason).toHaveBeenCalledWith(5, 'Machine says 75');
    expect(s.page.phase()).toBe('result');
    await s.run('save');
    expect(s.page.phase()).toBe('list');
    expect(api.waiting).toHaveBeenCalledTimes(2); // read again: others weigh too
  });

  it('not found: marked without any figure', async () => {
    const s = await weighing();
    await s.run('notFound');
    await s.run('confirmWeigh');
    expect(api.check.mock.calls[0][0]).toMatchObject({ found: false, grossWt: null, lessWt: null, touchPercent: null });
  });

  it("one's own packet is not opened; only an owner may, alone in the shop", async () => {
    const s = await open(OldGoldWeigh);
    s.page.pick({ id: 2 });
    expect([s.page.phase(), s.page.error()]).toEqual(['list', expect.stringContaining('OLD_GOLD_YOURS_LONG')]);
    role = 'OWNER';
    s.page.pick({ id: 2 });
    expect(s.page.phase()).toBe('weigh');
  });

  it('a lost answer sends the very same weighing again, and leaving asks first', async () => {
    const s = await weighing();
    api.check.mockRejectedValueOnce(refusal(0));
    await s.run('save');
    await s.run('confirmWeigh');
    expect(s.page.lost()).not.toBeNull();
    expect([s.enabled('save'), s.enabled('retry'), s.page.hasUnsavedChanges()]).toEqual([false, true, true]);
    await s.run('retry');
    expect(api.check.mock.calls[1][0]).toEqual(api.check.mock.calls[0][0]);
    expect([s.page.lost(), s.page.phase()]).toEqual([null, 'result']);
  });

  it('somebody was first: back to the list as it is now, with the reason above it', async () => {
    const s = await weighing();
    api.check.mockRejectedValueOnce(refusal(409, 'OLD_GOLD_IN_SAFE'));
    await s.run('save');
    await s.run('confirmWeigh');
    expect([s.page.phase(), s.page.error()]).toEqual(['list', 'OLD_GOLD_IN_SAFE']);
  });

  it('what is taken off must be less than the whole', async () => {
    const s = await weighing();
    s.page.value.set({ grossWt: 1, lessWt: 1, touchPercent: 75 });
    await s.settle();
    await s.run('save');
    expect(s.page.prompt()).toBeNull();
    expect(s.page.formMessages()[0]).toMatchObject({ field: 'lessWt' });
  });
});

describe('OldGoldBook (D22)', () => {
  it('opens with what is still open, shows sums per person, and a packet with its weighings', async () => {
    const s = await open(OldGoldBook);
    expect(api.list).toHaveBeenCalledWith({ show: 'OPEN', from: null, to: null });
    expect(s.text('oldGold.people')).toContain('-22,283.10');
    await s.page.open({ id: 1 });
    await s.settle();
    expect(s.text('oldGold.checks')).toContain('75.000');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await s.run('bill');
    expect(navigate).toHaveBeenCalledWith(['/sales/bill', 7]);
    await s.run('closeDetail');
    expect(s.page.detail()).toBeNull();
  });
  it('a packet leaves the safe only with a reason, once, and only for those who may', async () => {
    const s = await open(OldGoldBook);
    await s.page.open({ id: 1 });
    await s.settle();
    api.use.mockResolvedValue({ lot: { ...LOT, place: 'USED', useReason: 'New ring' }, checks: [CHECK], moves: [] });
    await s.run('use');
    await s.run('search'); // no reason: refused at the field
    expect(api.use).not.toHaveBeenCalled();
    s.page.useValue.set({ reason: ' New ring ' });
    await s.settle();
    await s.run('search');
    expect(api.use).toHaveBeenCalledWith(1, 'New ring');
    expect([s.text('oldGold.useReason'), s.enabled('use')]).toEqual([expect.stringContaining('New ring'), false]);
  });

  it('the auditor looks, and takes nothing out', async () => {
    denied = ['oldGold.send'];
    const s = await open(OldGoldBook);
    await s.page.open({ id: 1 });
    await s.settle();
    expect(s.enabled('use')).toBe(false);
  });

  it('a bar leads to the batch it was melted from: it has no bill', async () => {
    api.get.mockResolvedValue({ lot: { ...LOT, invoiceId: null, fromBatchId: 4 }, checks: [], moves: [] });
    const s = await open(OldGoldBook);
    await s.page.open({ id: 1 });
    await s.settle();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await s.run('bill');
    expect(navigate).toHaveBeenCalledWith(['/old-gold/batches', 4]);
  });
});

describe('OldGoldSend (D22, step 2)', () => {
  async function ticked(...ids: number[]) {
    const s = await open(OldGoldSend);
    s.page.selected.set(ids);
    s.page.value.set({ partyId: 9, paperNo: ' CH-7 ' });
    await s.settle();
    return s;
  }

  it('sums exactly what is ticked and warns about packets taken in only lately', async () => {
    const s = await ticked(1, 2);
    expect(s.page.sums()).toEqual({ count: 2, gross: '11.500', fine: '9.489', amount: '1,22,996.00' });
    expect(s.page.youngCount()).toBe(1);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await s.run('send');
    expect(confirm.ask).toHaveBeenCalledWith(expect.objectContaining({ message: 'OLD_GOLD_SEND_ASK_YOUNG' }));
    const body = api.send.mock.calls[0][0] as OldGoldSendRequest;
    expect(body).toEqual({ batchKey: expect.stringMatching(/^[0-9a-f-]{36}$/), partyId: 9, lotIds: [1, 2], paperNo: 'CH-7', note: null });
    expect(navigate).toHaveBeenCalledWith(['/old-gold/batches', 4], { replaceUrl: true });
    expect(s.page.hasUnsavedChanges()).toBe(false);
  });

  it('sends nothing without a packet, with two metals, or when the question is answered with no', async () => {
    const s = await ticked();
    await s.run('send');
    expect(s.page.write.error()).toContain('OLD_GOLD_TICK_SOME');
    s.page.selected.set([1, 3]);
    await s.run('send');
    expect(s.text('oldGold.twoMetals')).toBeDefined();
    confirm.ask.mockResolvedValue(false);
    s.page.selected.set([1]);
    await s.run('send');
    expect(api.send).not.toHaveBeenCalled();
  });

  it('a lost answer sends the very same batch again; nothing can be changed meanwhile', async () => {
    const s = await ticked(1);
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    api.send.mockRejectedValueOnce(refusal(0));
    await s.run('send');
    expect([s.enabled('send'), s.enabled('all'), s.enabled('retry'), s.page.hasUnsavedChanges()]).toEqual([false, false, true, true]);
    await s.run('retry');
    expect(api.send.mock.calls[1][0]).toEqual(api.send.mock.calls[0][0]);
    expect(s.page.write.lost()).toBeNull();
  });

  it('refused: the safe is read again, and a packet that is gone is no longer ticked', async () => {
    const s = await ticked(1, 2);
    api.send.mockRejectedValueOnce(refusal(409, 'OLD_GOLD_NOT_IN_SAFE'));
    api.safe.mockResolvedValue({ today: '2026-12-26', youngDays: 7, lots: [safeLot({ id: 2 })] });
    await s.run('send');
    expect([s.page.write.error(), s.page.selected()]).toEqual(['OLD_GOLD_NOT_IN_SAFE', [2]]);
  });
});

describe('OldGoldBatchPage and OldGoldBatches (D22, step 2)', () => {
  it('opens with what is still out, and shows the loss per receiver', async () => {
    const s = await open(OldGoldBatches);
    expect(api.batches).toHaveBeenCalledWith({ show: 'OUT', from: null, to: null });
    expect(s.text('oldGold.receivers')).toContain('Shree Refinery330.00029.4000.6002.00');
  });

  it('shows the loss while typing, sends exact figures once, and then what to write on the bar', async () => {
    const s = await open(OldGoldBatchPage, { id: '4' });
    s.page.value.set({ outcome: 'MELTED', barWt: 9.3, touchPercent: 99.5 });
    await s.settle();
    expect(s.page.preview()).toEqual({ back: '9.254', loss: '0.135' }); // 9.2535 rounded once, as the server does
    await s.run('save');
    const body = api.finish.mock.calls[0][1] as OldGoldResultRequest;
    expect(body).toEqual({
      resultKey: expect.stringMatching(/^[0-9a-f-]{36}$/), outcome: 'MELTED', barWt: '9.300', touchPercent: '99.500', saleAmount: null, charges: null, paperNo: null, note: null,
    });
    expect([s.text('oldGold.loss'), s.text('oldGold.barNo')]).toEqual([expect.stringContaining('0.135 (1.44 %)'), expect.anything()]);
    expect([s.enabled('save'), s.page.hasUnsavedChanges()]).toEqual([false, false]);
  });

  it('sold: a weight typed before is not sent', async () => {
    const s = await open(OldGoldBatchPage, { id: '4' });
    s.page.value.set({ outcome: 'SOLD', barWt: 9.3, touchPercent: 99.5, saleAmount: 121000.5 });
    await s.settle();
    await s.run('save');
    expect(api.finish.mock.calls[0][1]).toMatchObject({ outcome: 'SOLD', barWt: null, touchPercent: null, saleAmount: '121000.50' });
  });

  it('somebody recorded it first: their result is shown, with the reason above it', async () => {
    const s = await open(OldGoldBatchPage, { id: '4' });
    s.page.value.set({ outcome: 'BACK' });
    await s.settle();
    api.finish.mockRejectedValueOnce(refusal(409, 'OLD_GOLD_BATCH_DONE'));
    api.batch.mockResolvedValue({ batch: MELTED, lots: LOTS });
    await s.run('save');
    expect([s.page.write.error(), s.page.open()]).toEqual(['OLD_GOLD_BATCH_DONE', false]);
  });

  it('the auditor sees that it is still out, and no form', async () => {
    denied = ['oldGold.send'];
    const s = await open(OldGoldBatchPage, { id: '4' });
    expect([s.page.open(), s.text('oldGold.stillOut')]).toEqual([false, expect.anything()]);
  });
});
