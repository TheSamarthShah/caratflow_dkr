import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { afterEach, beforeAll, expect, it, vi } from 'vitest';
import { SessionService } from '../core/auth/session.service';
import { provideCfUi } from '../cf-ui.providers';
import { AppLayout } from './app-layout';
import { AppMenuOpener } from './app-menu-panel/app-menu-opener';

/**
 * jsdom has no Popover API. This stub is just enough for the panel: showPopover / hidePopover fire a
 * `beforetoggle` event with newState synchronously, as a browser does. Light dismiss (Esc pressed outside
 * the search box, a click outside) is the browser's job and is checked by hand in a real browser.
 */
beforeAll(() => {
  const proto = HTMLElement.prototype as unknown as Record<string, unknown>;
  if (typeof proto['showPopover'] === 'function') return;
  const fire = (el: HTMLElement, newState: 'open' | 'closed') => {
    const e = new Event('beforetoggle') as Event & { newState: string };
    e.newState = newState;
    el.dispatchEvent(e);
  };
  Object.assign(proto, {
    showPopover(this: HTMLElement) {
      if (this.hasAttribute('data-test-open')) return;
      fire(this, 'open');
      this.setAttribute('data-test-open', '');
      // jsdom never focuses anything inside a [popover] (to it, one is never shown): lift it while open.
      this.removeAttribute('popover');
    },
    hidePopover(this: HTMLElement) {
      if (!this.hasAttribute('data-test-open')) return;
      fire(this, 'closed');
      this.removeAttribute('data-test-open');
      this.setAttribute('popover', 'auto');
    },
  });
});

const f9 = vi.fn();
const mayLeave = signal(true);

/** A screen like the bill: a scan box, an F9 shortcut, and `mayLeave` playing its unsaved-changes guard. */
@Component({
  selector: 'app-fake-screen',
  template: '<input data-cf-field="scan" />',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
class FakeScreen {
  constructor() {
    inject(ScreenActionRegistry).register(
      [{ id: 'post', label: 'POST', shortcut: 'F9', enabled: signal(true), run: f9 }],
      { destroyRef: inject(DestroyRef) },
    );
  }
}

@Component({ selector: 'app-other-screen', template: '', changeDetection: ChangeDetectionStrategy.OnPush })
class OtherScreen {}

async function setup() {
  mayLeave.set(true);
  f9.mockClear();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(),
      provideRouter([
        { path: '', component: FakeScreen, canDeactivate: [() => mayLeave()] },
        { path: '**', component: OtherScreen },
      ]),
      {
        provide: SessionService,
        useValue: {
          signedIn: signal(true),
          session: () => ({ fullName: 'Owner', branchName: 'Main' }),
          tabOwner: () => ({ fullName: 'Owner', branchName: 'Main' }),
          otherUser: () => null,
          ownUntil: () => null,
          can: () => true,
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(AppLayout);
  document.body.appendChild(fixture.nativeElement);
  const router = TestBed.inject(Router);
  await router.navigateByUrl('/');
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const scan = root.querySelector<HTMLInputElement>('[data-cf-field="scan"]')!;
  scan.focus();

  const key = async (init: KeyboardEventInit) => {
    (document.activeElement ?? document.body).dispatchEvent(new KeyboardEvent('keydown', { bubbles: true, cancelable: true, ...init }));
    await fixture.whenStable();
  };
  const search = () => root.querySelector<HTMLInputElement>('[data-cf-field="menuSearch"]')!;
  const type = async (text: string) => {
    search().value = text;
    search().dispatchEvent(new Event('input'));
    await fixture.whenStable();
  };
  const isOpen = () => root.querySelector('[data-cf-part="appMenu"]')!.hasAttribute('data-test-open');
  return { fixture, root, router, scan, key, search, type, isOpen, openMenu: () => key({ key: 'm', code: 'KeyM', altKey: true }) };
}

afterEach(() => document.body.replaceChildren());

it('Esc closes the menu and gives the focus back to the scan box, not to the Menu button', async () => {
  const { scan, key, openMenu, search, isOpen } = await setup();

  await openMenu();
  expect(isOpen()).toBe(true);
  expect(document.activeElement).toBe(search()); // the search box has the focus

  await key({ key: 'Escape', code: 'Escape' });
  expect(isOpen()).toBe(false);
  expect(document.activeElement).toBe(scan);
});

it('opens with an empty box at once, before anything is rendered: the next keys may come immediately', async () => {
  const { key, openMenu, search, type } = await setup();
  await openMenu();
  await type('Branches');
  await key({ key: 'Escape', code: 'Escape' });
  void openMenu(); // not awaited: no render yet
  expect(search().value).toBe('');
});

it('when the unsaved-changes guard refuses to leave, the focus goes back to the scan box', async () => {
  const { fixture, router, scan, openMenu } = await setup();
  mayLeave.set(false);

  await openMenu();
  const entry = document.querySelector<HTMLAnchorElement>('[data-cf-action="open:/s/party"]')!;
  entry.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 }));
  await fixture.whenStable();

  expect(router.url).toBe('/'); // refused: still on the screen
  expect(document.activeElement).toBe(scan);
});

it("the screen's F9 does nothing while the panel is open, and Alt+M closes the panel", async () => {
  const { key, openMenu, isOpen, scan } = await setup();

  await openMenu();
  await key({ key: 'F9', code: 'F9' });
  expect(f9).not.toHaveBeenCalled();

  await openMenu(); // Alt+M again
  expect(isOpen()).toBe(false);
  expect(document.activeElement).toBe(scan);

  await key({ key: 'F9', code: 'F9' }); // the screen's shortcuts are back
  expect(f9).toHaveBeenCalledOnce();
});

it('a scan with no matching screen: Enter does not navigate, selects the text and says the tag was not added', async () => {
  const { root, router, key, openMenu, search, type, isOpen } = await setup();

  await openMenu();
  await type('T00123');
  await key({ key: 'Enter', code: 'Enter' });

  expect(router.url).toBe('/');
  expect(isOpen()).toBe(true);
  expect([search().selectionStart, search().selectionEnd]).toEqual([0, 6]); // the next typing replaces it
  // Without loaded texts MessageService shows the key itself.
  expect(root.querySelector('[data-cf-field="menuLine"]')!.textContent).toContain('MENU_NO_MATCH_SCAN');
});

it('typing filters, Down/Enter open the marked screen, and the current screen is aria-current', async () => {
  const { fixture, root, router, key, openMenu, type } = await setup();

  await openMenu();
  // Texts are the keys here (RATE_HISTORY_TITLE, CHANGE_HISTORY_TITLE): both contain it, in APP_MENU order.
  await type('hist');
  const hits = [...root.querySelectorAll('[role="option"]')].map((a) => a.getAttribute('data-cf-action'));
  expect(hits).toEqual(['open:/s/rate-history', 'open:/s/change-history']);
  await key({ key: 'ArrowDown', code: 'ArrowDown' });
  await key({ key: 'Enter', code: 'Enter' });
  await fixture.whenStable();
  expect(router.url).toBe('/s/change-history');

  await openMenu();
  expect(root.querySelector('[aria-current="page"]')!.getAttribute('data-cf-action')).toBe('open:/s/change-history');
});

it("Home's type-to-search opens the panel with the typed text already filtered, the focus in the box", async () => {
  const { root, search, isOpen, fixture } = await setup();

  TestBed.inject(AppMenuOpener).open('hist');
  await fixture.whenStable();

  expect(isOpen()).toBe(true);
  expect(document.activeElement).toBe(search());
  expect(search().value).toBe('hist');
  const hits = [...root.querySelectorAll('[role="option"]')].map((a) => a.getAttribute('data-cf-action'));
  expect(hits).toEqual(['open:/s/rate-history', 'open:/s/change-history']);
  expect(root.querySelector('.amp__item--marked')!.getAttribute('data-cf-action')).toBe('open:/s/rate-history');
});
