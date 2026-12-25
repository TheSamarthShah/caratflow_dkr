import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { beforeEach, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../../cf-ui.providers';
import { SessionService } from '../../../../core/auth/session.service';
import { LabelApi, LabelSettings } from '../label-api';
import { LabelFormat } from '../label-layout';
import { LabelPrintService } from '../label-print.service';
import { LabelSetup } from './label-setup';

const size = (preset: string, widthMm: number, heightMm: number, w: number): LabelFormat => ({
  preset, widthMm, heightMm, gapMm: 3, part1: { x: 0, y: 0, w, h: heightMm }, part2: { x: w, y: 0, w, h: heightMm }, part2Turned: false,
});
const [BIG, USUAL] = [size('100X15', 100, 15, 30), size('81X12', 81, 12, 27.5)];
const STORED: LabelSettings = { format: USUAL, shopName: null, branchName: 'Main', presets: [BIG, USUAL], rowVersion: 0 };
const api = { settings: vi.fn(), saveSettings: vi.fn(), print: vi.fn() };

beforeEach(() => {
  localStorage.clear();
  api.settings.mockReset().mockResolvedValue(STORED);
  api.saveSettings.mockReset().mockImplementation(async (b: { format: LabelFormat; shopName: string }) => ({ ...STORED, ...b, rowVersion: 1 }));
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]), { provide: LabelApi, useValue: api },
      { provide: SessionService, useValue: { can: () => true, session: signal({ branchName: 'Main' }), accessToken: signal(null) } },
    ],
  });
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 4; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
async function open() {
  const fixture = TestBed.createComponent(LabelSetup);
  await settle(fixture);
  return fixture;
}
const page = (f: ComponentFixture<LabelSetup>) => f.nativeElement as HTMLElement;
const run = async (f: ComponentFixture<LabelSetup>, id: string) => {
  await TestBed.inject(ScreenActionRegistry).run(id);
  await settle(f);
};

it('a ready-made size brings its own numbers, and the driver steps follow', async () => {
  const f = await open();
  const cs = f.componentInstance;
  expect(cs.format()).toEqual(USUAL);
  cs['form']()!.set({ preset: '100X15', gapMm: 2 }, 'user');
  await settle(f);
  expect(cs.format()).toEqual({ ...BIG, gapMm: 2 });
  expect(page(f).querySelector('app-label-sheet svg')).not.toBeNull();
});

it('shows the whole example, however high the label is', async () => {
  const f = await open();
  const cs = f.componentInstance;
  for (const heightMm of [10, 15, 60]) {
    cs['form']()!.set({ preset: 'OWN', heightMm, part1H: 8, part2H: 8 }, 'user');
    await settle(f);
    expect(cs.preview()!.zoom * heightMm * 96 / 25.4).toBeLessThanOrEqual(114.01);
  }
});

it('saves the label for the shop and the printer for this PC only', async () => {
  const f = await open();
  f.componentInstance['form']()!.set({ shopName: ' Ganesh ' }, 'user');
  f.componentInstance.pcValue.set({ dpi: '300', shiftXMm: 0.5, shiftYMm: null });
  await settle(f);
  await run(f, 'save');
  expect(api.saveSettings).toHaveBeenCalledExactlyOnceWith({ format: USUAL, shopName: 'Ganesh', rowVersion: 0 });
  expect(TestBed.inject(LabelPrintService).printer()).toEqual({ dpi: 300, shiftXMm: 0.5, shiftYMm: 0 });
  expect(page(f).querySelector('[data-cf-field="labels.saved"]')).not.toBeNull();
});

it('prints the test label with what is on the screen, and counts nothing', async () => {
  const test = vi.spyOn(TestBed.inject(LabelPrintService), 'printTest').mockResolvedValue();
  const f = await open();
  f.componentInstance['form']()!.set({ preset: '100X15' }, 'user');
  await settle(f);
  await run(f, 'test');
  expect(test).toHaveBeenCalledExactlyOnceWith(BIG, { dpi: 203, shiftXMm: 0, shiftYMm: 0 });
  expect(api.print).not.toHaveBeenCalled();
  expect(api.saveSettings).not.toHaveBeenCalled();
});

it('an own size with a missing number neither saves nor prints', async () => {
  const test = vi.spyOn(TestBed.inject(LabelPrintService), 'printTest').mockResolvedValue();
  const f = await open();
  f.componentInstance['form']()!.set({ preset: 'OWN' }, 'user');
  await settle(f); // now the numbers can be typed
  f.componentInstance['form']()!.set({ part1W: null }, 'user');
  await settle(f);
  await run(f, 'save');
  await run(f, 'test');
  expect(api.saveSettings).not.toHaveBeenCalled();
  expect(test).not.toHaveBeenCalled();
});

it('shows a refusal at its field, and without an answer says that nobody knows', async () => {
  const f = await open();
  api.saveSettings.mockRejectedValueOnce({ success: false, status: 422, traceId: 'x',
    messages: [{ code: 'LABEL_PART_OUTSIDE', severity: 'ERROR', displayType: 'INLINE', text: 'Outside', field: 'part2X' }] });
  await run(f, 'save');
  expect(f.componentInstance.formMessages()).toMatchObject([{ field: 'part2X', text: 'Outside' }]);
  api.saveSettings.mockRejectedValueOnce(new HttpErrorResponse({ status: 0 }));
  await run(f, 'save');
  expect(page(f).querySelector('[data-cf-field="labels.error"]')!.textContent).toContain('LABEL_SAVE_UNKNOWN');
  expect(page(f).querySelector('[data-cf-field="labels.saved"]')).toBeNull();
});
