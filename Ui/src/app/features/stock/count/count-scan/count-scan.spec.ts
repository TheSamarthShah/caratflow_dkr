import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../../cf-ui.providers';
import { Permission } from '../../../../core/auth/permissions';
import { SessionService } from '../../../../core/auth/session.service';
import { CountApi, CountDto, OpenCount, ScanAnswer, ScanRequest } from '../count-api';
import { CountSound } from '../count-sound';
import { KeyTiming } from '../key-timing';
import { CountScan } from './count-scan';

const jwt = (uid: string) => `h.${btoa(JSON.stringify({ cid: '1', uid, bid: '1' })).replace(/=+$/, '')}.s`;
const OPEN: OpenCount = {
  id: 12, categoryName: null, startedOn: '2026-12-24', startedAt: '2026-12-24T04:32:00Z', startedBy: 'Meena', fromEarlierDay: false, scanned: 0, scannedByMe: 0,
};
const LIVE = {
  head: {}, typed: 0, moved: 0, scanners: [{ name: 'Ravi', pieces: 388, lastAt: '2026-12-24T08:00:00Z' }],
  totals: [
    { outcome: 'FOUND', purityCode: '22K', pieces: 1204, grossWt: 1, netWt: 1, fineWt: 1 },
    { outcome: 'MISSING', purityCode: '22K', pieces: 746, grossWt: 1, netWt: 1, fineWt: 1 },
  ],
} as unknown as CountDto;
const found = (code: string, extra: Partial<ScanAnswer> = {}): ScanAnswer => ({
  code: code.trim().toUpperCase(), answer: 'FOUND', repeat: false, firstBy: null, firstAt: null, categoryName: 'Ring', purityCode: '22K', grossWt: 4.31, billNo: null, removedReason: null, ...extra,
});
/** What the interceptor throws: our envelope. Status 0 = no answer. */
const failure = (status: number, code: string) => ({ success: false, traceId: 'T', timestamp: '', status, messages: [{ code, text: code, severity: 'ERROR', displayType: 'DIALOG' }] });
const OFFLINE = failure(0, 'NETWORK_ERROR');

const api = {
  open: vi.fn<() => Promise<OpenCount | null>>(), scan: vi.fn<(id: number, body: ScanRequest) => Promise<ScanAnswer>>(),
  get: vi.fn(), end: vi.fn(),
};
const sound = { on: signal(true), toggle: vi.fn(), found: vi.fn(), problem: vi.fn() };
let user: { uid: string; name: string; manager: boolean };
let clock = 0;

beforeEach(() => {
  localStorage.clear();
  user = { uid: 'u1', name: 'Asha', manager: false };
  api.open.mockReset().mockResolvedValue(OPEN);
  api.scan.mockReset().mockImplementation(async (_, body) => found(body.code));
  api.get.mockReset().mockResolvedValue(LIVE);
  api.end.mockReset().mockResolvedValue({ count: LIVE, alreadyEnded: false });
  for (const f of [sound.toggle, sound.found, sound.problem]) f.mockReset();
  setUp();
});
afterEach(() => vi.useRealTimers());

function setUp() {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]),
      { provide: CountApi, useValue: api }, { provide: CountSound, useValue: sound },
      { provide: SessionService, useValue: {
        accessToken: signal(jwt(user.uid)), session: signal({ fullName: user.name }),
        can: (p: string) => p === Permission.stockCount || user.manager,
      } },
    ],
  });
  vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
}

async function open() {
  const fixture = TestBed.createComponent(CountScan);
  document.body.appendChild(fixture.nativeElement);
  await settle(fixture);
  return fixture;
}
async function settle(fixture: ComponentFixture<CountScan>) {
  for (let i = 0; i < 4; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
const el = (f: ComponentFixture<CountScan>, field: string) => (f.nativeElement as HTMLElement).querySelector<HTMLElement>(`[data-cf-field="${field}"]`);
const box = (f: ComponentFixture<CountScan>) => el(f, 'scan') as HTMLInputElement;

/** What a scanner (or a person, with a slow `gap`) does: one keydown per character, then Enter. */
function keys(f: ComponentFixture<CountScan>, text: string, gap = 10) {
  const input = box(f);
  const press = (key: string) => {
    const e = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
    Object.defineProperty(e, 'timeStamp', { value: (clock += gap) });
    input.dispatchEvent(e);
  };
  for (const c of text) {
    press(c);
    input.value += c;
  }
  press('Enter');
}
const press = (key: string, init: KeyboardEventInit = {}) => document.body.dispatchEvent(new KeyboardEvent('keydown', { key, code: key, bubbles: true, cancelable: true, ...init }));
const stored = () => Object.keys(localStorage).filter((k) => k.startsWith('cf.count.scan.'));

describe('scanning', () => {
  it('takes 2,000 fast scans: the box is free at once, each is sent once and in order, the page keeps 20', async () => {
    const f = await open();
    const codes = Array.from({ length: 2000 }, (_, i) => `RG${String(i).padStart(5, '0')}`);
    for (const code of codes) {
      keys(f, code);
      if (box(f).value !== '') throw new Error('the box still holds the last scan');
    }
    await vi.waitFor(() => expect(api.scan).toHaveBeenCalledTimes(2000), { timeout: 20_000 });
    await settle(f);
    expect(api.scan.mock.calls.map(([, b]) => b.code)).toEqual(codes);
    expect(new Set(api.scan.mock.calls.map(([, b]) => b.scanKey)).size).toBe(2000);
    expect(f.nativeElement.querySelectorAll('.count-last li')).toHaveLength(20);
    expect(f.componentInstance.numbers()).toEqual({ n: '2,000', mine: '2,000' });
    expect(stored()).toHaveLength(0);
    expect(document.activeElement).toBe(box(f));
  }, 40_000);

  it('a lost connection keeps the scans, and sends them again with the same keys', async () => {
    const f = await open();
    api.scan.mockRejectedValue(OFFLINE);
    keys(f, 'RG00001');
    keys(f, 'RG00002');
    keys(f, 'RG00003');
    await settle(f);
    expect(api.scan).toHaveBeenCalledTimes(1); // the others wait behind it
    expect(el(f, 'offline')?.textContent).toContain('COUNT_NO_CONNECTION');
    expect(stored()).toHaveLength(3);
    expect(el(f, 'kept')?.textContent).toBe('RG00003'); // not the answer to an earlier piece
    expect(el(f, 'answer')).toBeNull();

    api.scan.mockImplementation(async (_, body) => found(body.code));
    press('r', { altKey: true, code: 'KeyR' });
    await settle(f);
    const sent = api.scan.mock.calls.map(([id, b]) => [id, b.code]);
    expect(sent).toEqual([[12, 'RG00001'], [12, 'RG00001'], [12, 'RG00002'], [12, 'RG00003']]);
    expect(api.scan.mock.calls[1][1].scanKey).toBe(api.scan.mock.calls[0][1].scanKey);
    expect(el(f, 'offline')).toBeNull();
    expect(stored()).toHaveLength(0);
  });

  it('sends again by itself, also when every try fails at once', async () => {
    const f = await open();
    vi.useFakeTimers();
    api.scan.mockRejectedValue(OFFLINE);
    keys(f, 'RG00001');
    await vi.advanceTimersByTimeAsync(11_000);
    expect(api.scan).toHaveBeenCalledTimes(3);
    api.scan.mockImplementation(async (_, body) => found(body.code));
    window.dispatchEvent(new Event('online'));
    await vi.advanceTimersByTimeAsync(10);
    expect(api.scan).toHaveBeenCalledTimes(4);
    expect(stored()).toHaveLength(0);
  });

  it('a refresh loses nothing; only the person who scanned sends it, and others are told', async () => {
    const f = await open();
    api.scan.mockRejectedValue(OFFLINE);
    keys(f, 'RG00001');
    await settle(f);
    const key = api.scan.mock.calls[0][1].scanKey;
    f.destroy();
    api.scan.mockReset().mockImplementation(async (_, body) => found(body.code));

    user = { uid: 'u2', name: 'Ravi', manager: false };
    setUp();
    const other = await open();
    expect(api.scan).not.toHaveBeenCalled();
    expect(other.componentInstance.outbox.others).toEqual(['Asha']);
    expect(el(other, 'othersWaiting')).not.toBeNull();
    other.destroy();

    user = { uid: 'u1', name: 'Asha', manager: false };
    setUp();
    const again = await open();
    expect(api.scan).toHaveBeenCalledTimes(1);
    expect(api.scan.mock.calls[0][1]).toMatchObject({ scanKey: key, code: 'RG00001' });
    expect(api.scan.mock.calls[0][1].waitedMs).toBeGreaterThan(0);
    expect(again.componentInstance.latest()?.code).toBe('RG00001');
  });

  it('lists the scans that came too late for a closed count, until they are noted', async () => {
    const f = await open();
    api.scan.mockRejectedValue(failure(409, 'STOCK_COUNT_ENDED'));
    api.open.mockResolvedValue(null);
    keys(f, 'RG00001');
    keys(f, 'RG00002');
    await settle(f);
    expect(el(f, 'notCounted')?.textContent).toContain('RG00001, RG00002');
    expect(el(f, 'ended')).not.toBeNull();
    f.destroy();

    setUp(); // a refresh does not hide them, and does not send them again
    api.scan.mockClear();
    const again = await open();
    expect(el(again, 'notCounted')?.textContent).toContain('RG00001, RG00002');
    expect(api.scan).not.toHaveBeenCalled();
    press('k', { altKey: true, code: 'KeyK' });
    await settle(again);
    expect(el(again, 'notCounted')).toBeNull();
    expect(stored()).toHaveLength(0);
  });

  it('keeps a scan the server failed on, or refused for another reason than the count', async () => {
    const f = await open();
    api.scan.mockRejectedValueOnce(failure(500, 'INTERNAL_ERROR'));
    keys(f, 'RG00001');
    await settle(f);
    expect(stored()).toHaveLength(1);
    api.scan.mockRejectedValueOnce(failure(403, 'PERMISSION_DENIED'));
    await f.componentInstance.queue.retry();
    await settle(f);
    expect(stored()).toHaveLength(1);
    expect(el(f, 'offline')?.textContent).toContain('PERMISSION_DENIED');
  });

  it('says so when this PC cannot keep scans', async () => {
    const f = await open();
    const full = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error('quota'); });
    keys(f, 'RG00001');
    await settle(f);
    full.mockRestore();
    expect(el(f, 'unsafe')).not.toBeNull();
    expect(api.scan).toHaveBeenCalledTimes(1);
  });

  it.each<[Partial<ScanAnswer>, string, boolean]>([
    [{}, 'COUNT_ANSWER_FOUND', true],
    [{ repeat: true, firstBy: 'Ravi', firstAt: '2026-12-24T05:11:00Z' }, 'COUNT_ANSWER_REPEAT', false],
    [{ answer: 'SOLD', billNo: 'MAIN/2627/000002' }, 'COUNT_ANSWER_SOLD', false],
    [{ answer: 'SOLD', repeat: true }, 'COUNT_ANSWER_REPEAT COUNT_ANSWER_SOLD', false],
    [{ answer: 'OTHER_BRANCH', categoryName: null, purityCode: null, grossWt: null }, 'COUNT_ANSWER_OTHER_BRANCH', false],
  ])('shows %o big, with its own sound', async (extra, text, good) => {
    const f = await open();
    api.scan.mockResolvedValue(found('RG00001', extra));
    keys(f, 'RG00001');
    await settle(f);
    expect(el(f, 'answer')?.textContent).toBe(text);
    expect([sound.found.mock.calls.length, sound.problem.mock.calls.length]).toEqual(good ? [1, 0] : [0, 1]);
    expect(f.componentInstance.numbers().n).toBe(extra.repeat ? '0' : '1');
    expect(el(f, 'piece')?.textContent).toBe(extra.answer === 'OTHER_BRANCH' ? '' : 'Ring · 22K · 4.310 UNIT_G');
  });

  it('marks what was typed or pasted, not what was scanned', async () => {
    const f = await open();
    keys(f, 'RG00001', 10);
    keys(f, 'RG00002', 120);
    box(f).value = 'RG00003'; // pasted: no keys
    keys(f, '');
    await settle(f);
    expect(api.scan.mock.calls.map(([, b]) => b.typed)).toEqual([false, true, true]);
    const held = new KeyTiming();
    for (let i = 0; i < 5; i++) held.key({ key: '1', timeStamp: i * 30, repeat: i > 0, ctrlKey: false, metaKey: false, altKey: false });
    expect(held.take(5)).toBe(true); // a held key repeats as fast as a scanner
  });
});

describe('what each person sees', () => {
  it('a cashier: nothing expected or missing is asked for or shown, and nothing can be closed', async () => {
    const f = await open();
    keys(f, 'RG00001');
    await settle(f);
    expect(api.get).not.toHaveBeenCalled();
    expect(el(f, 'progress')).toBeNull();
    expect((f.nativeElement as HTMLElement).textContent).not.toMatch(/COUNT_PROGRESS|MISSING|EXPECTED/);
    press('F9');
    await settle(f);
    expect(f.nativeElement.querySelector('[data-cf-part="end"], [data-cf-action="end"]')).toBeNull();
    expect(TestBed.inject(ScreenActionRegistry).list().map((a) => a.id)).toEqual(['sound', 'retry', 'noted']);
  });

  it('a cashier without an open count is told whom to ask; an old count warns', async () => {
    api.open.mockResolvedValue(null);
    const none = await open();
    expect(el(none, 'noCount')?.textContent).toContain('COUNT_NONE_ASK');
    expect(box(none)).toBeNull();
    none.destroy();
    api.open.mockResolvedValue({ ...OPEN, fromEarlierDay: true });
    expect(el(await open(), 'oldCount')).not.toBeNull();
  });

  it('F8 switches the sound', async () => {
    await open();
    press('F8');
    expect(sound.toggle).toHaveBeenCalledTimes(1);
  });
});

describe('closing', () => {
  beforeEach(() => {
    user.manager = true;
    setUp();
  });

  it('the numbers of someone who may close follow the scans', async () => {
    const f = await open();
    vi.useFakeTimers();
    api.get.mockClear();
    keys(f, 'RG00001');
    keys(f, 'RG00002');
    await vi.advanceTimersByTimeAsync(3_100);
    expect(api.get).toHaveBeenCalledTimes(1);
  });

  it('takes F9 twice; a held F9 and Enter do nothing', async () => {
    const f = await open();
    expect(f.componentInstance.progress()).toEqual({ expected: '1,950', missing: '746', toCheck: '0' });
    press('F9');
    press('F9', { repeat: true });
    await settle(f);
    expect(f.componentInstance.panel()).toBe('close');
    expect(el(f, 'scanners')?.children).toHaveLength(1);
    keys(f, '');
    f.nativeElement.querySelector('[data-cf-action="confirmEnd"]').dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    await settle(f);
    expect(api.end).not.toHaveBeenCalled();

    press('F9');
    await settle(f);
    expect(api.end).toHaveBeenCalledExactlyOnceWith(12, 'close', null);
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledWith(['/stock/counts', 12]);
  });

  it('a scan while it asks is counted and takes the question away; waiting scans stop the close', async () => {
    const f = await open();
    press('F9');
    await settle(f);
    keys(f, 'RG00001');
    await settle(f);
    expect(f.componentInstance.panel()).toBeNull();
    expect(api.scan).toHaveBeenCalledTimes(1);

    api.scan.mockRejectedValue(OFFLINE);
    keys(f, 'RG00002');
    await settle(f);
    press('F9');
    await settle(f);
    press('F9');
    await settle(f);
    expect(el(f, 'endError')?.textContent).toBe('COUNT_WAITING_FIRST');
    expect(api.end).not.toHaveBeenCalled();
  });

  it('no answer: stays, and pressing F9 again is safe', async () => {
    const f = await open();
    api.end.mockRejectedValueOnce(OFFLINE);
    press('F9');
    await settle(f);
    press('F9');
    await settle(f);
    expect(el(f, 'endError')?.textContent).toBe('COUNT_NO_ANSWER');
    press('F9');
    await settle(f);
    expect(api.end).toHaveBeenCalledTimes(2);
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledTimes(1);
  });

  it('cancelling needs a reason, and Escape goes back to the scan box', async () => {
    const f = await open();
    press('x', { altKey: true, code: 'KeyX' });
    await settle(f);
    expect(document.activeElement).toBe(el(f, 'reason'));
    press('F9');
    await settle(f);
    expect(el(f, 'endError')?.textContent).toBe('STOCK_COUNT_REASON_REQUIRED');
    press('Escape');
    await settle(f);
    expect(f.componentInstance.panel()).toBeNull();
    expect(document.activeElement).toBe(box(f));

    press('x', { altKey: true, code: 'KeyX' });
    await settle(f);
    f.componentInstance.reason.set(' Fire drill ');
    press('F9');
    await settle(f);
    expect(api.end).toHaveBeenCalledExactlyOnceWith(12, 'cancel', 'Fire drill');
  });
});
