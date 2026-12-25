import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../../cf-ui.providers';
import { SessionService } from '../../../../core/auth/session.service';
import { MessageService } from '../../../../core/services/message.service';
import { CountApi, CountDto, CountHead, CountPiece } from '../count-api';
import { CountList } from '../count-list/count-list';
import { CountResult } from './count-result';

const HEAD: CountHead = {
  id: 12, categoryName: null, status: 'CLOSED', startedOn: '2026-12-24', startedAt: '2026-12-24T04:32:00Z', startedBy: 'Meena',
  endedOn: '2026-12-24', endedAt: '2026-12-24T08:10:00Z', endedBy: 'Meena', cancelReason: null, fromEarlierDay: false,
};
const COUNT: CountDto = {
  head: HEAD, typed: 6, moved: 2, relabelled: 1, scanners: [],
  totals: [
    { outcome: 'FOUND', purityCode: '22K', pieces: 1947, grossWt: 0.1, netWt: 0.1, fineWt: 0.1 },
    { outcome: 'MISSING', purityCode: '22K', pieces: 3, grossWt: 0.2, netWt: 0.2, fineWt: 0.2 },
    { outcome: 'UNEXPECTED', purityCode: null, pieces: 2, grossWt: 0, netWt: 0, fineWt: 0 },
  ],
};
const piece = (extra: Partial<CountPiece>): CountPiece => ({
  code: 'RG00077', outcome: 'MISSING', why: null, moved: false, typed: false, tagId: 77, categoryName: 'Ring', purityCode: '22K', grossWt: 8.12, netWt: 8, fineWt: 7.3,
  scannedAt: null, scannedBy: null, movementType: 'ENTRY', movementAt: '2026-11-02T05:00:00Z', movementBy: 'Ravi', movementReason: null, movementBillNo: null,
  sinceType: null, sinceAt: null, sinceBillNo: null, estimates: 'MAIN/E2627/000031 (20/12/2026, Asha)', labelPrints: 0, labelLastAt: null, labelLastBy: null, ...extra,
});
const api = { get: vi.fn(), pieces: vi.fn(), list: vi.fn(), start: vi.fn() };
let manager: boolean;

beforeEach(() => {
  manager = true;
  api.get.mockReset().mockResolvedValue(COUNT);
  api.pieces.mockReset().mockResolvedValue({ rows: [piece({})], total: 1 });
  api.list.mockReset().mockResolvedValue({ rows: [{ ...HEAD, missing: 3, toCheck: 0, unexpected: 2 }], total: 1 });
  api.start.mockReset().mockResolvedValue(COUNT);
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]), { provide: CountApi, useValue: api },
      { provide: SessionService, useValue: { can: () => manager, session: signal({ branchName: 'Main' }), accessToken: signal(null) } },
    ],
  });
  const messages = TestBed.inject(MessageService);
  const resolve = messages.resolve.bind(messages);
  vi.spyOn(messages, 'resolve').mockImplementation((code, params, field) =>
    ({ ...resolve(code, params, field), text: params ? `${code}(${Object.values(params).join('|')})` : code }));
  vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 4; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
async function open() {
  const fixture = TestBed.createComponent(CountResult);
  fixture.componentRef.setInput('id', '12');
  await settle(fixture);
  return fixture;
}

describe('CountResult', () => {
  it('adds expected per purity exactly, and lists the missing pieces first', async () => {
    const f = await open();
    const [k22, nameless] = f.componentInstance.blocks();
    expect(k22.lines[0]).toEqual({ label: 'COUNT_EXPECTED', pieces: '1,950', gross: '0.300', net: '0.300', fine: '0.300' });
    expect(nameless).toEqual({ purity: 'COUNT_NO_DETAILS', lines: [{ label: 'COUNT_GROUP_UNEXPECTED', pieces: '2', gross: '', net: '', fine: '' }] });
    expect(api.pieces).toHaveBeenCalledExactlyOnceWith(12, 'MISSING', expect.objectContaining({ page: { index: 0, size: 50 } }));
    expect(f.componentInstance.rows()[0]).toMatchObject({ movement: 'COUNT_MOVE_ENTRY · 02/11/2026 10:30 · Ravi', estimates: 'MAIN/E2627/000031 (20/12/2026, Asha)' });
  });

  it('switches groups by key', async () => {
    const f = await open();
    await TestBed.inject(ScreenActionRegistry).run('groupTYPED');
    await settle(f);
    expect(api.pieces).toHaveBeenLastCalledWith(12, 'TYPED', expect.anything());
    expect(f.componentInstance.sizes()?.TYPED).toBe('6');
  });

  it('lists found pieces whose label was printed again, with a neutral hint (D26)', async () => {
    api.pieces.mockResolvedValue({ rows: [
      piece({ outcome: 'FOUND', labelPrints: 3, labelLastAt: '2026-12-23T09:00:00Z', labelLastBy: 'Asha' }),
      piece({ outcome: 'FOUND', labelPrints: 1, labelLastAt: '2026-12-23T09:00:00Z', labelLastBy: 'Asha' }),
      piece({ outcome: 'MISSING', labelPrints: 1, labelLastAt: '2026-12-23T09:00:00Z', labelLastBy: 'Asha' }),
      piece({ outcome: 'MISSING', labelPrints: null }),
    ], total: 4 });
    const f = await open();
    expect(f.nativeElement.querySelector('[data-cf-field="relabelledHint"]')).toBeNull();
    expect(TestBed.inject(ScreenActionRegistry).actions().find((a) => a.shortcut === 'Alt+8')?.id).toBe('groupRELABELLED');
    await TestBed.inject(ScreenActionRegistry).run('groupRELABELLED');
    await settle(f);
    expect(api.pieces).toHaveBeenLastCalledWith(12, 'RELABELLED', expect.anything());
    expect(f.componentInstance.sizes()?.RELABELLED).toBe('1');
    expect(f.nativeElement.querySelector('[data-cf-field="relabelledHint"]').textContent).toContain('COUNT_RELABELLED_HINT');
    expect(f.componentInstance.rows().map((r) => r['note'])).toEqual([
      'COUNT_LABELS(3|23/12/2026 14:30|Asha)', '', 'COUNT_LABELS(1|23/12/2026 14:30|Asha)', '',
    ]);
  });

  it('says a sold piece politely, and what happened after the count', async () => {
    api.pieces.mockResolvedValue({ rows: [
      piece({ code: 'A', outcome: 'UNEXPECTED', why: 'SOLD', movementBillNo: 'B/1' }), piece({ code: 'B', sinceType: 'SALE', sinceBillNo: 'B/2', sinceAt: '2026-12-24T09:00:00Z' }),
      piece({ code: 'C', outcome: 'LEFT', why: 'SOLD', movementBillNo: 'B/3', typed: true }),
    ], total: 3 });
    const notes = (await open()).componentInstance.rows().map((r) => r['note']);
    expect(notes).toEqual(['COUNT_ANSWER_SOLD(B/1|)', 'COUNT_SINCE(COUNT_MOVE_SALE · B/2 · 24/12/2026 14:30)', 'COUNT_WHY_SOLD(B/3|) COUNT_TYPED']);
  });

  it('opens a missing piece with the Remove reason written, other pieces without', async () => {
    const f = await open();
    const navigate = TestBed.inject(Router).navigate;
    f.componentInstance.open({ ...piece({}) });
    expect(navigate).toHaveBeenLastCalledWith(['/stock/tag', 77], { state: { removeReason: 'COUNT_REMOVE_REASON(12|24/12/2026)' } });
    f.componentInstance.open({ ...piece({ outcome: 'LEFT' }) });
    expect(navigate).toHaveBeenLastCalledWith(['/stock/tag', 77], { state: {} });
    f.componentInstance.open({ ...piece({ outcome: 'UNEXPECTED', tagId: null }) });
    expect(navigate).toHaveBeenCalledTimes(2);
  });

  it('an auditor sees that a count is open, and no numbers', async () => {
    api.get.mockResolvedValue({ head: { ...HEAD, status: 'OPEN', endedOn: null, endedAt: null, endedBy: null }, totals: null, typed: null, moved: null, relabelled: null, scanners: null });
    const f = await open();
    expect(f.nativeElement.querySelector('[data-cf-field="stillOpen"]').textContent).toContain('COUNT_OPEN_WAIT');
    expect(f.nativeElement.querySelector('cf-grid, table')).toBeNull();
    expect(api.pieces).not.toHaveBeenCalled();
  });

  it('prints every page of pieces, and only the paper', async () => {
    const f = await open();
    api.pieces.mockReset().mockResolvedValueOnce({ rows: [piece({ code: 'P1' })], total: 2 }).mockResolvedValueOnce({ rows: [piece({ code: 'P2', outcome: 'UNEXPECTED', why: 'UNKNOWN', tagId: null })], total: 2 });
    let paper = '';
    vi.spyOn(window, 'print').mockImplementation(() => {
      expect(document.body.classList.contains('cf-printing')).toBe(true);
      paper = document.querySelector('body > .cf-print-host')!.textContent!;
      window.dispatchEvent(new Event('afterprint'));
    });
    await f.componentInstance.print();
    expect(api.pieces.mock.calls.map(([, group, q]) => [group, q.page.index])).toEqual([[null, 0], [null, 1]]);
    for (const part of ['Main', 'P1', 'P2', '1,950', 'COUNT_WHY_UNKNOWN', 'COUNT_CLOSED_AT(24/12/2026 13:40|Meena)']) expect(paper).toContain(part);
    expect(document.querySelector('.cf-print-host')).toBeNull();
    expect(document.body.classList.contains('cf-printing')).toBe(false);
  });
});

describe('CountList', () => {
  async function list() {
    const fixture = TestBed.createComponent(CountList);
    await settle(fixture);
    return fixture;
  }

  it('starts a count of the whole branch and goes to the scanning screen', async () => {
    const f = await list();
    expect(f.componentInstance.rows()[0]).toMatchObject({ startedAt: '24/12/2026 10:02', category: 'COUNT_WHOLE_BRANCH', missing: 3 });
    const registry = TestBed.inject(ScreenActionRegistry);
    await registry.run('newCount');
    await settle(f);
    await registry.run('start');
    expect(api.start).toHaveBeenCalledExactlyOnceWith(null);
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledWith(['/stock/count']);
  });

  it('says when one is open already', async () => {
    api.start.mockRejectedValue({ success: false, traceId: 'T', timestamp: '', status: 409, messages: [{ code: 'STOCK_COUNT_ALREADY_OPEN', text: 'Open already', severity: 'ERROR', displayType: 'DIALOG' }] });
    const f = await list();
    const registry = TestBed.inject(ScreenActionRegistry);
    await registry.run('newCount');
    await settle(f);
    await registry.run('start');
    await settle(f);
    expect(f.nativeElement.querySelector('[data-cf-field="startError"]').textContent).toContain('Open already');
  });

  it('an auditor only looks', async () => {
    manager = false;
    const f = await list();
    expect(f.nativeElement.querySelector('[data-cf-action="newCount"]')).toBeNull();
    expect(TestBed.inject(ScreenActionRegistry).list().map((a) => a.id)).toEqual(['reload']);
  });
});
