import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ErrorHandler } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { environment } from '../../../environments/environment';
import { ClientLogService } from '../services/client-log.service';
import { MessageService } from '../services/message.service';
import { NewVersionNotice } from '../services/new-version-notice';
import { GlobalClientErrorHandler } from './global-error.handler';

const LOG = `${environment.apiBaseUrl}/common/client-log`;
const nativeError = console.error;
let http: HttpTestingController;
let handler: ErrorHandler;
let notice: NewVersionNotice;
let messages: MessageService;

beforeEach(() => {
  console.error = vi.fn();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), { provide: ErrorHandler, useClass: GlobalClientErrorHandler }],
  });
  http = TestBed.inject(HttpTestingController);
  handler = TestBed.inject(ErrorHandler);
  notice = TestBed.inject(NewVersionNotice);
  messages = TestBed.inject(MessageService);
});
afterEach(() => {
  vi.useRealTimers();
  console.error = nativeError;
  http.verify();
});

it.each([
  new TypeError('Failed to fetch dynamically imported module: https://shop/chunk-AB12CD34.js'),
  new TypeError('error loading dynamically imported module: https://shop/chunk-AB12CD34.js'),
  new TypeError('Importing a module script failed.'),
  Object.assign(new Error('Loading chunk 42 failed.'), { name: 'ChunkLoadError' }),
])('a screen that cannot load (new version): the Reload notice, no reload, no bug report, no dialog (%s)', (error) => {
  const reload = vi.spyOn(notice, 'reload').mockImplementation(() => undefined);
  handler.handleError({ rejection: error }); // as an unhandled promise rejection arrives
  expect(notice.shown()).toBe(true);
  expect(reload).not.toHaveBeenCalled();
  http.expectNone(LOG);
  expect(messages.activeDialog()).toBeNull();
});

it('the same error in a loop is sent once and shown once', () => {
  vi.useFakeTimers();
  for (let i = 0; i < 20; i++) handler.handleError(new Error('x is undefined'));
  http.expectOne(LOG);
  expect(messages.activeDialog()?.code).toBe('CLIENT_ERROR');
  messages.closeDialog();
  vi.advanceTimersByTime(10 * 60_000);
  handler.handleError(new Error('x is undefined')); // still the same error, ten minutes later
  http.expectNone(LOG);
  expect(messages.activeDialog()).toBeNull();
  vi.useRealTimers();
});

it('a different error is still sent', () => {
  handler.handleError(new Error('first'));
  handler.handleError(new Error('second'));
  expect(http.match(LOG)).toHaveLength(2);
});

it('an error inside the handler never starts a loop and never escapes', () => {
  const logs = TestBed.inject(ClientLogService);
  const logError = vi.spyOn(logs, 'logError').mockImplementation(() => {
    handler.handleError(new Error('while handling')); // re-enters: must not recurse
    throw new Error('the handler failed');
  });
  expect(() => handler.handleError(new Error('boom'))).not.toThrow();
  expect(logError).toHaveBeenCalledTimes(1);
});
