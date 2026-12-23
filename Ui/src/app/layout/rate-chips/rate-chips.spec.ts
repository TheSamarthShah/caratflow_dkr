import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../../environments/environment';
import { SessionService } from '../../core/auth/session.service';
import { CurrentRates, TodayRates, TopBarRate } from '../../core/rates/today-rates';
import { LoadingService } from '../../core/services/loading.service';
import { RateDataSource } from '../../features/masters/rate/rate.data-source';
import { provideCfUi } from '../../cf-ui.providers';
import { RateChips } from './rate-chips';

const URL = `${environment.apiBaseUrl}/rates/current`;
const envelope = (data: unknown) => ({ success: true, data, messages: [], traceId: 't', timestamp: '' });
const rate = (purityCode: string, metalType: string, ratePerGram: number | null, startedToday = true): TopBarRate =>
  ({ purityCode, purityName: purityCode, metalType, ratePerGram, effectiveFrom: ratePerGram ? '2026-12-23T03:00:00Z' : null, startedToday });
/** 20:00 UTC: 01:30 the next morning in India. */
const AT = '2026-12-22T20:00:00Z';
const today = (at = AT): CurrentRates => ({
  at,
  rates: [rate('AU916', 'GOLD', 7123.4567), rate('AU750', 'GOLD', 5830), rate('AG999', 'SILVER', 96.5)],
});

/** A session whose user, branch and rights a test can change, like sign-in / sign-out does. */
function fakeSession() {
  const user = signal<{ clientCode: string; userId: string; branchName: string } | null>(
    { clientCode: 'DEV', userId: 'admin', branchName: 'Main' });
  const rights = signal(true);
  return {
    user, rights,
    service: { signedIn: () => user() !== null, session: user, can: () => rights() },
  };
}

async function setup() {
  const session = fakeSession();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([{ path: '**', children: [] }]),
      { provide: SessionService, useValue: session.service }, RateDataSource,
    ],
  });
  const fixture = TestBed.createComponent(RateChips);
  fixture.autoDetectChanges(); // render again whenever a signal it reads changes, like the running app
  document.body.appendChild(fixture.nativeElement);
  const http = TestBed.inject(HttpTestingController);
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await Promise.resolve(); // the answer is applied after an await in refresh()
    TestBed.tick();
    await fixture.whenStable();
  };
  /** Answers the open request(s) for the rates. */
  const answer = async (body: CurrentRates | 'fail') => {
    for (const req of http.match(URL)) {
      if (body === 'fail') req.flush(null, { status: 0, statusText: 'offline' });
      else req.flush(envelope(body));
    }
    await settle();
  };
  const chip = (code: string) => root.querySelector<HTMLAnchorElement>(`[data-cf-rate="${code}"]`);
  await settle();
  return { fixture, http, root, session, settle, answer, chip, rates: TestBed.inject(TodayRates) };
}

afterEach(() => {
  vi.useRealTimers();
  document.body.replaceChildren();
});

describe('today\'s rates in the top bar', () => {
  it('22K and 18K per 10 g and silver per kg, exact, with en-IN grouping; a click opens the rate screen', async () => {
    const { answer, chip, root } = await setup();
    await answer(today());

    expect(chip('AU916')!.textContent).toContain('₹71,234.567'); // 7123.4567 × 10: nothing rounded
    expect(chip('AU916')!.textContent).toContain('RATE_CHIP_PER_10G');
    expect(chip('AU750')!.textContent).toContain('₹58,300');
    expect(chip('AG999')!.textContent).toContain('₹96,500');
    expect(chip('AG999')!.textContent).toContain('RATE_CHIP_PER_KG');
    expect(root.querySelectorAll('.app-rate--unset')).toHaveLength(0);

    chip('AU916')!.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 }));
    await TestBed.inject(Router).navigated;
    await new Promise((r) => setTimeout(r));
    expect(TestBed.inject(Router).url).toBe('/s/rate');
  });

  it('no rate, or one not started today: "Set today\'s rate" in the error colour, never the old number', async () => {
    const { answer, chip } = await setup();
    await answer({ at: AT, rates: [rate('AU916', 'GOLD', 7000, false), rate('AU750', 'GOLD', null, false), rate('AG999', 'SILVER', 96.5)] });

    for (const code of ['AU916', 'AU750']) {
      expect(chip(code)!.classList).toContain('app-rate--unset');
      expect(chip(code)!.textContent).toContain('RATE_SET_TODAY');
      expect(chip(code)!.textContent).not.toContain('₹');
    }
    expect(chip('AG999')!.classList).not.toContain('app-rate--unset');
  });

  it('hidden when signed out or without rates.view, and the numbers are gone at once', async () => {
    const { answer, root, session, settle, http } = await setup();
    await answer(today());
    expect(root.querySelector('[data-cf-field="todayRates"]')).not.toBeNull();

    session.rights.set(false);
    await settle();
    expect(root.querySelector('[data-cf-field="todayRates"]')).toBeNull();
    expect(http.match(URL)).toHaveLength(0); // and not asked for

    session.rights.set(true);
    session.user.set(null);
    await settle();
    expect(root.querySelector('[data-cf-field="todayRates"]')).toBeNull();
    expect(http.match(URL)).toHaveLength(0);
  });

  it('another branch or user starts from nothing: the old answer on its way is dropped', async () => {
    const { http, answer, session, settle, rates } = await setup();
    const old = http.expectOne(URL);
    session.user.set({ clientCode: 'DEV', userId: 'admin', branchName: 'Mumbai' });
    await settle();
    old.flush(envelope(today())); // Main's answer arrives after the switch
    await settle();
    expect(rates.current()).toBeNull();
    await answer({ at: AT, rates: [rate('AU916', 'GOLD', 7200)] });
    expect(rates.current()!.rates).toHaveLength(1);
  });

  it('after a failed refresh the old numbers stay, marked with the time they were read at (IST)', async () => {
    const { answer, chip, root, rates } = await setup();
    await answer(today());
    void rates.refresh();
    await answer('fail');

    expect(chip('AU916')!.textContent).toContain('₹71,234.567');
    expect(chip('AU916')!.classList).toContain('app-rate--stale');
    // RATE_CHIPS_AS_OF with { time: '01:30' }: 20:00 UTC is 01:30 in India (the test texts show the code only).
    expect(root.querySelector('[data-cf-field="ratesAsOf"]')).not.toBeNull();

    void rates.refresh();
    await answer(today('2026-12-23T04:00:00Z'));
    expect(root.querySelector('[data-cf-field="ratesAsOf"]')).toBeNull();
    expect(chip('AU916')!.classList).not.toContain('app-rate--stale');
  });

  it('shows the time in IST whatever the PC clock says: 20:00 UTC → 01:30', async () => {
    const { answer, fixture, rates } = await setup();
    await answer(today());
    void rates.refresh();
    await answer('fail');
    const asOf = (fixture.componentInstance as unknown as { asOf: () => string | null }).asOf();
    expect(asOf).toBe('01:30');
  });

  it('refreshes every 5 minutes while the page is visible, not while hidden, and when the window gets the focus', async () => {
    vi.useFakeTimers();
    const { http, answer } = await setup();
    await answer(today());

    await vi.advanceTimersByTimeAsync(TodayRates.REFRESH_MS);
    expect(http.match(URL)).toHaveLength(1);

    const hidden = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
    await vi.advanceTimersByTimeAsync(TodayRates.REFRESH_MS);
    expect(http.match(URL)).toHaveLength(0);
    hidden.mockRestore();

    window.dispatchEvent(new Event('focus'));
    expect(http.match(URL)).toHaveLength(1);
  });

  it('refreshes after a rate was saved, and the poll never moves the loading bar', async () => {
    const { http, answer } = await setup();
    await answer(today());
    const loading = TestBed.inject(LoadingService);

    const saved = TestBed.inject(RateDataSource).save({
      add: [{ purityId: 3, sellRatePerGram: '7300', buyRatePerGram: '7200', effectiveFrom: '' }], update: [], delete: [],
    });
    http.expectOne(`${environment.apiBaseUrl}/rates/save`).flush(envelope({ insertedKeys: [1], rowVersions: { '1': 1 } }));
    await saved;
    const refresh = http.expectOne(URL);
    expect(loading.isLoading()).toBe(false);
    refresh.flush(envelope(today()));
  });
});
