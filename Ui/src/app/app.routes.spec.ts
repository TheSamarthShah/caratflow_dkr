import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { provideRouter, Routes, TitleStrategy, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { routes } from './app.routes';
import { provideCfUi } from './cf-ui.providers';
import { MessageService } from './core/services/message.service';
import { PageTitle } from './core/services/page-title';
import { SCREEN_ROUTES } from './features/masters/screens.routes';

const TEXTS: Record<string, string> = {
  APP_NAME: 'CaratFlow',
  MENU_HOME: 'Home',
  STOCK_TITLE: 'Stock',
  PARTY_TITLE: 'Parties',
  MENU_DEV_GRID: 'Grid playground',
  PAGE_NOT_FOUND_TITLE: "This page doesn't exist",
};

function setup(config: Routes): void {
  TestBed.configureTestingModule({
    providers: [
      provideRouter(config, withComponentInputBinding()),
      { provide: TitleStrategy, useExisting: PageTitle },
      provideHttpClient(),
      provideHttpClientTesting(),
      provideCfUi(),
    ],
  });
  TestBed.inject(MessageService).dictionary.set(
    Object.fromEntries(Object.entries(TEXTS).map(([code, text]) => [code, { severity: 'INFO', displayType: 'INLINE', text }])),
  );
}

const title = () => {
  TestBed.tick(); // PageTitle writes the title in an effect
  return TestBed.inject(Title).getTitle();
};

describe('unknown addresses', () => {
  beforeEach(() => setup(routes));

  it('show "This page doesn\'t exist" inside the app frame, with a link home', async () => {
    const harness = await RouterTestingHarness.create();
    for (const url of ['/nope', '/stock/xyz', '/sales/xyz']) {
      await harness.navigateByUrl(url);
      const page = harness.fixture.nativeElement as HTMLElement;
      expect(page.querySelector('app-layout app-not-found'), url).not.toBeNull();
      expect(page.querySelector('app-not-found a[data-cf-action="home"]')?.getAttribute('href')).toBe('/');
      expect(title()).toBe("This page doesn't exist · CaratFlow");
    }
  });

  it('do not swallow the developer screens: /dev/* comes before the frame', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/dev/grid-playground');
    const page = harness.fixture.nativeElement as HTMLElement;
    expect(page.querySelector('app-not-found')).toBeNull();
    expect(page.querySelector('app-layout')).toBeNull();
    expect(title()).toBe('Grid playground · CaratFlow');
  });
});

describe('JSON screens (/s/:screenId)', () => {
  // The screens' own routes, without the frame's sign-in guard; '**' stands in for the frame's not-found route.
  beforeEach(() =>
    setup([
      { path: 's', children: SCREEN_ROUTES },
      { path: '**', title: 'PAGE_NOT_FOUND_TITLE', loadComponent: () => import('./features/not-found/not-found').then((m) => m.NotFound) },
    ]),
  );

  it('take their tab title from the screen config', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/s/party');
    expect(title()).toBe('Parties · CaratFlow');
  });

  it('an unregistered screen id is the same "page doesn\'t exist", not a configuration error', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/s/nope');
    const page = harness.fixture.nativeElement as HTMLElement;
    expect(page.querySelector('app-not-found')).not.toBeNull();
    expect(page.querySelector('cf-screen-host')).toBeNull();
    expect(title()).toBe("This page doesn't exist · CaratFlow");
  });
});

describe('PageTitle', () => {
  beforeEach(() => setup(routes));

  it('a screen text replaces the route title while its owner keeps it; another owner cannot clear it', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/nope');
    const pageTitle = TestBed.inject(PageTitle);
    const bill = {};
    pageTitle.show(bill, 'Bill CF/0042');
    expect(title()).toBe('Bill CF/0042 · CaratFlow');
    pageTitle.clear({});
    expect(title()).toBe('Bill CF/0042 · CaratFlow');
    pageTitle.show(bill, null);
    expect(title()).toBe("This page doesn't exist · CaratFlow");
  });

  it('follows the language: new texts rewrite the title without a navigation', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/nope');
    const messages = TestBed.inject(MessageService);
    messages.dictionary.update((d) => ({ ...d, PAGE_NOT_FOUND_TITLE: { ...d['PAGE_NOT_FOUND_TITLE'], text: 'यह पेज नहीं है' } }));
    expect(title()).toBe('यह पेज नहीं है · CaratFlow');
  });
});
