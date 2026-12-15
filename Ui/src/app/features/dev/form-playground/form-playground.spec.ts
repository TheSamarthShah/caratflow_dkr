import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideCfLookupSource } from '@cf/ui/core';
import { describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { ClientLogService } from '../../../core/services/client-log.service';
import { FakePartyLookupSource } from './fake-party-lookup.source';
import { FormPlayground } from './form-playground';

describe('FormPlayground', () => {
  function setup() {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: ClientLogService, useValue: { logError: vi.fn() } },
        provideCfUi(),
        provideCfLookupSource(FakePartyLookupSource),
      ],
    });
    return TestBed.createComponent(FormPlayground);
  }

  it('renders both parts on the first pass (the template must not read parts before the forms exist)', async () => {
    const fixture = setup();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[data-cf-part="header"] [data-cf-field="tagNo"]')).toBeTruthy();
    expect(el.querySelector('[data-cf-part="details"] [data-cf-field="grossWt"]')).toBeTruthy();
    expect(el.querySelector('[data-cf-action="save"]')?.textContent).toContain('ACTION_SAVE');
  });

  it('Save with an empty form lists the errors of BOTH parts in one summary', async () => {
    const fixture = setup();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    el.querySelector<HTMLButtonElement>('[data-cf-action="save"]')!.click();
    await fixture.whenStable();
    const items = [...el.querySelectorAll('.summary__link')].map((b) => b.textContent?.trim());
    expect(items).toEqual(expect.arrayContaining([expect.stringContaining('TAG_NO'), expect.stringContaining('TAG_GROSS_WT')]));
  });
});
