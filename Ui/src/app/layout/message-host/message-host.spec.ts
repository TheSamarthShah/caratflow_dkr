import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { ApiMessage } from '../../core/models/api.model';
import { MessageService } from '../../core/services/message.service';
import { NewVersionNotice } from '../../core/services/new-version-notice';
import { MessageHost } from './message-host';

// jsdom has no showModal(): these do what the browser does with `open` and with the focus. The real thing (top layer,
// inert page) is checked in a browser.
const proto = HTMLDialogElement.prototype;
const had = { showModal: proto.showModal, close: proto.close };
let field: HTMLInputElement;
let messages: MessageService;

beforeEach(() => {
  let before: HTMLElement | null = null;
  proto.showModal = function () { before = document.activeElement as HTMLElement; this.open = true; };
  proto.close = function () { this.open = false; before?.focus(); };
  field = document.body.appendChild(document.createElement('input'));
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  messages = TestBed.inject(MessageService);
});
afterEach(() => {
  Object.assign(proto, had);
  field.remove();
});

async function render() {
  const fixture = TestBed.createComponent(MessageHost);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const show = async (code: string, over: Partial<ApiMessage> = {}) => {
    messages.dispatch({ code, text: `${code} text`, severity: 'ERROR', displayType: 'DIALOG', ...over });
    await fixture.whenStable();
  };
  const press = async (key: string) => {
    const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
    document.activeElement!.dispatchEvent(event);
    await fixture.whenStable();
    return event;
  };
  return { fixture, root, show, press, dialog: root.querySelector('dialog')! };
}

it('toasts: status, errors as alert, closed by their button, and the focus stays where it was', async () => {
  const { fixture, root, show } = await render();
  field.focus();
  await show('SAVED', { displayType: 'TOAST', severity: 'SUCCESS' });
  await show('FAILED', { displayType: 'TOAST' });
  expect([...root.querySelectorAll('.cf-toast')].map((t) => t.getAttribute('role'))).toEqual(['status', 'alert']);
  expect(document.activeElement).toBe(field);
  root.querySelector<HTMLElement>('[data-cf-field="toast.FAILED"] button')!.click();
  await fixture.whenStable();
  expect(messages.toasts().map((t) => t.code)).toEqual(['SAVED']);
});

it('the dialog takes the focus to its button, shows the next message on Esc, and gives the focus back', async () => {
  const { show, press, dialog, root, fixture } = await render();
  field.focus();
  await show('A');
  await show('B', { title: 'Second' });
  const button = () => root.querySelector<HTMLElement>('[data-cf-action="closeMessage"]')!;
  expect(dialog.open).toBe(true);
  expect(dialog.textContent).toContain('A text');
  expect(document.activeElement).toBe(button());

  expect((await press('Escape')).defaultPrevented).toBe(true);
  expect(dialog.open).toBe(true);
  expect(dialog.textContent).toContain('B text');
  expect(document.activeElement).toBe(button());

  button().click(); // what Enter does on a focused button
  await fixture.whenStable();
  expect(dialog.open).toBe(false);
  expect(document.activeElement).toBe(field);
});

it('no shortcut of the screen behind works while the dialog is open', async () => {
  const run = vi.fn();
  TestBed.inject(ScreenActionRegistry).register([{ id: 'save', label: 'SAVE', shortcut: 'F10', enabled: signal(true), run }]);
  const { show, press } = await render();
  field.focus();
  await show('A');
  await press('F10');
  expect(run).not.toHaveBeenCalled();
  await press('Escape');
  await press('F10');
  expect(run).toHaveBeenCalledOnce();
});

it('a new version: the notice stays until the user acts, and only the Reload button reloads', async () => {
  const fixture = TestBed.createComponent(MessageHost);
  const notice = TestBed.inject(NewVersionNotice);
  const reload = vi.spyOn(notice, 'reload').mockImplementation(() => undefined);
  notice.report(new TypeError('Failed to fetch dynamically imported module: /chunk-AB12CD34.js'));
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const bar = root.querySelector('[data-cf-part="newVersion"]');
  expect(bar?.textContent).toContain('APP_NEW_VERSION');
  expect(reload).not.toHaveBeenCalled();
  expect(document.activeElement).not.toBe(root.querySelector('[data-cf-action="reloadApp"]')); // never takes the focus
  (root.querySelector('[data-cf-action="reloadApp"]') as HTMLButtonElement).click();
  expect(reload).toHaveBeenCalledTimes(1);
  (root.querySelector('[data-cf-action="closeNewVersion"]') as HTMLButtonElement).click();
  await fixture.whenStable();
  expect(root.querySelector('[data-cf-part="newVersion"]')).toBeNull();
});
