import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { ApiMessage } from '../models/api.model';
import { MessageService } from './message.service';

const message = (code: string, over: Partial<ApiMessage> = {}): ApiMessage =>
  ({ code, text: code, severity: 'ERROR', displayType: 'TOAST', ...over });
let messages: MessageService;

beforeEach(() => {
  vi.useFakeTimers();
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  messages = TestBed.inject(MessageService);
});
afterEach(() => vi.useRealTimers());
const toasts = () => messages.toasts().map((t) => t.code);

it('the same toast twice in a row is shown once; after another one it is news again', () => {
  for (const code of ['A', 'A', 'B', 'A']) expect(messages.dispatch(message(code))).toBe(true);
  expect(toasts()).toEqual(['A', 'B', 'A']);
});

it('an error stays; good news goes after 4 s, counted from its last repeat', () => {
  messages.dispatch(message('ERR'));
  messages.dispatch(message('OK', { severity: 'SUCCESS' }));
  vi.advanceTimersByTime(3000);
  messages.dispatch(message('OK', { severity: 'SUCCESS' }));
  vi.advanceTimersByTime(3000);
  expect(toasts()).toEqual(['ERR', 'OK']);
  vi.advanceTimersByTime(1000);
  expect(toasts()).toEqual(['ERR']);
});

it('a second dialog waits for the first; the same one is not shown again', () => {
  const dialog = (code: string) => message(code, { displayType: 'DIALOG' });
  for (const code of ['A', 'A', 'B', 'B', 'A']) messages.dispatch(dialog(code));
  expect(messages.activeDialog()?.code).toBe('A');
  messages.closeDialog();
  expect(messages.activeDialog()?.code).toBe('B');
  messages.closeDialog();
  expect(messages.activeDialog()).toBeNull();
});

it('an INLINE message is not shown here, and says so', () => {
  expect(messages.dispatchMany([message('A', { displayType: 'INLINE' })])).toBe(false);
  expect(messages.dispatchMany([message('A', { displayType: 'INLINE' }), message('B')])).toBe(true);
  expect(toasts()).toEqual(['B']);
});
