import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal, Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router, withComponentInputBinding } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../cf-ui.providers';
import { SessionService } from '../../core/auth/session.service';
import { OldGoldBook } from './book/book';
import { OldGoldApi, OldGoldCheck, OldGoldCheckRequest, OldGoldLot, OldGoldWaiting } from './old-gold-api';
import { OldGoldWeigh } from './weigh/weigh';

const waiting = (over: Partial<OldGoldWaiting> = {}): OldGoldWaiting =>
  ({ id: 1, lotNo: 'MAIN/2627/000123-1', metalType: 'GOLD', takenOn: '2026-12-26', takenBy: 'Meena', mine: false, missing: false, ...over });
const LOT: OldGoldLot = {
  id: 1, lotNo: 'MAIN/2627/000123-1', invoiceId: 7, takenOn: '2026-12-26', takenBy: 'Meena', description: 'Old chain', metalType: 'GOLD',
  grossWt: 10.5, lessWt: 0.25, netWt: 10.25, touchPercent: 91.6, fineWt: 9.389, amount: 122995.9, place: 'SAFE', checks: 1, checkedBy: 'Ravi',
  fineDiffWt: -1.701, diffAmount: -22283.1, firstDiffAmount: null, reasonMissing: true, samePerson: false,
};
const CHECK: OldGoldCheck = {
  id: 5, checkNo: 1, found: true, grossWt: 10.5, lessWt: 0.25, netWt: 10.25, touchPercent: 75, fineWt: 7.688, grossDiffWt: 0, fineDiffWt: -1.701,
  diffAmount: -22283.1, limitAmount: 500, needsReason: true, samePerson: false, checkedAt: '2026-12-26T12:00:00Z', checkedBy: 'Ravi', reason: null,
};
/** A failed call as the interceptor hands it on. */
const refusal = (status: number, code?: string) => ({
  success: false, data: null, traceId: 't', timestamp: '', status,
  messages: code ? [{ code, text: code, title: null, severity: 'ERROR', displayType: 'DIALOG', field: null }] : [],
});

const api = { waiting: vi.fn(), check: vi.fn(), reason: vi.fn(), list: vi.fn(), get: vi.fn() };
let role = 'CASHIER';

beforeEach(() => {
  role = 'CASHIER';
  for (const f of Object.values(api)) f.mockReset();
  api.waiting.mockResolvedValue([waiting(), waiting({ id: 2, lotNo: 'MAIN/2627/000124-1', mine: true })]);
  api.check.mockResolvedValue({ lot: LOT, check: CHECK, alreadySaved: false });
  api.reason.mockImplementation((_id: number, reason: string) => Promise.resolve({ ...CHECK, reason }));
  api.list.mockResolvedValue({ lots: [LOT], people: [{ name: 'Meena', packets: 3, amount: 200000, open: 1, diffAmount: -22283.1 }] });
  api.get.mockResolvedValue({ lot: LOT, checks: [CHECK], moves: [{ fromPlace: null, toPlace: 'COUNTER', movedAt: '2026-12-26T06:00:00Z', movedBy: 'Meena' }] });
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([], withComponentInputBinding()), { provide: OldGoldApi, useValue: api },
      { provide: SessionService, useValue: { signedIn: () => true, can: () => true, session: () => ({ branchName: 'Main', role }), accessToken: signal(null) } },
    ],
  });
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
async function open<T>(type: Type<T>) {
  const fixture = TestBed.createComponent(type);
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
});
