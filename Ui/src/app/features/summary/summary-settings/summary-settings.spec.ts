import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { SessionService } from '../../../core/auth/session.service';
import { SummaryApi, SummarySettingsData } from '../summary-api';
import { SummarySettings } from './summary-settings';

const STORED: SummarySettingsData = { sendAt: '22:30', discountLimit: 2000, sendOn: false, phone: null, canSend: true, rowVersion: 0 };
const api = { settings: vi.fn(), saveSettings: vi.fn() };

beforeEach(() => {
  api.settings.mockReset().mockResolvedValue(STORED);
  api.saveSettings.mockReset();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]), { provide: SummaryApi, useValue: api },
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
  const fixture = TestBed.createComponent(SummarySettings);
  await settle(fixture);
  return fixture;
}
const page = (f: ComponentFixture<SummarySettings>) => f.nativeElement as HTMLElement;
const save = async (f: ComponentFixture<SummarySettings>) => {
  await TestBed.inject(ScreenActionRegistry).run('save');
  await settle(f);
};

describe('SummarySettings (D23)', () => {
  it('says what leaves the shop and what silence means before anything is switched on', async () => {
    const f = await open();
    expect(page(f).querySelector('[data-cf-field="settings.privacy"]')!.textContent).toContain('SUMMARY_PRIVACY');
    expect(page(f).querySelector('[data-cf-field="settings.silence"]')!.textContent).toContain('SUMMARY_SILENCE');
    expect(page(f).querySelector('[data-cf-field="settings.cannotSend"]')).toBeNull();
    expect(f.componentInstance.value()['sendOn']).toBe(false);
  });

  it('saves what was typed with the row version, then empties the second number', async () => {
    api.saveSettings.mockResolvedValue({ ...STORED, sendOn: true, phone: '+919876501234', rowVersion: 1 });
    const f = await open();
    f.componentInstance.value.set({ sendAt: '21:15', discountLimit: 750.5, sendOn: true, phone: ' 98765 01234 ', phoneAgain: '9876501234' });
    await settle(f);
    await save(f);
    expect(api.saveSettings).toHaveBeenCalledWith({ sendAt: '21:15', discountLimit: '750.50', sendOn: true, phone: '98765 01234', phoneAgain: '9876501234', rowVersion: 0 });
    expect(page(f).querySelector('[data-cf-field="settings.saved"]')).not.toBeNull();
    expect(f.componentInstance.value()).toMatchObject({ phone: '+919876501234', phoneAgain: null });
    expect(f.componentInstance.stored()!.rowVersion).toBe(1);
  });

  it('shows refusals at their fields, and without an answer says that nobody knows', async () => {
    const f = await open();
    const message = { code: 'SUMMARY_CANNOT_SEND', severity: 'ERROR', displayType: 'INLINE', text: 'Not yet', field: 'sendOn' };
    api.saveSettings.mockRejectedValueOnce({ success: false, status: 422, messages: [message], traceId: 'x' });
    await save(f);
    expect(f.componentInstance.formMessages()).toMatchObject([{ field: 'sendOn', text: 'Not yet' }]);
    api.saveSettings.mockRejectedValueOnce(new HttpErrorResponse({ status: 0 }));
    await save(f);
    expect(page(f).querySelector('[data-cf-field="settings.error"]')!.textContent).toContain('SUMMARY_SAVE_UNKNOWN');
    expect(page(f).querySelector('[data-cf-field="settings.saved"]')).toBeNull();
  });
});
