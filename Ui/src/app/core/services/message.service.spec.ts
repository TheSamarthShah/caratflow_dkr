import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiMessage } from '../models/api.model';
import { knownLanguage, MessageService } from './message.service';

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

describe('languages (D9)', () => {
  const bundle = (lang: string, texts: Record<string, string>) => ({
    success: true,
    data: { lang, version: 'v', messages: Object.fromEntries(Object.entries(texts).map(([k, text]) => [k, { severity: 'INFO', displayType: 'INLINE', text }])) },
  });
  const answer = (http: HttpTestingController, lang: string, texts: Record<string, string>) =>
    http.expectOne((r) => r.url.endsWith('/common/messages') && r.params.get('lang') === lang).flush(bundle(lang, texts));
  const settle = () => vi.advanceTimersByTimeAsync(0);
  afterEach(() => { localStorage.clear(); document.documentElement.lang = ''; });

  it('an unknown or missing stored language is English', () => {
    expect(knownLanguage('fr')).toBe('en');
    expect(knownLanguage(null)).toBe('en');
    expect(knownLanguage('gu')).toBe('gu');
  });

  it('switches in place, keeps the English texts for the prints, and sets <html lang>', async () => {
    const http = TestBed.inject(HttpTestingController);
    void messages.init('en');
    answer(http, 'en', { SAVE: 'Save', PRINT_DATE: 'Date' });
    await settle();

    const switching = messages.setLanguage('hi');
    expect(messages.resolve('SAVE').text).toBe('Save'); // the old language stays until the new texts are there: never a code
    answer(http, 'hi', { SAVE: 'सेव करें', PRINT_DATE: 'Date' });
    answer(http, 'en', { SAVE: 'Save', PRINT_DATE: 'Date' });
    await switching;

    expect(messages.currentLang()).toBe('hi');
    expect(localStorage.getItem('cf_lang')).toBe('hi');
    expect(document.documentElement.lang).toBe('hi');
    expect(messages.resolve('SAVE').text).toBe('सेव करें');
    expect(messages.resolveEnglish('SAVE')).toBe('Save');
  });

  it('a fast second switch wins even when the first answer comes last', async () => {
    const http = TestBed.inject(HttpTestingController);
    void messages.setLanguage('hi');
    void messages.setLanguage('gu');
    answer(http, 'gu', { SAVE: 'સેવ કરો' });
    answer(http, 'hi', { SAVE: 'सेव करें' });
    for (const r of http.match((r) => r.params.get('lang') === 'en')) r.flush(bundle('en', { SAVE: 'Save' }));
    await settle();
    expect(messages.resolve('SAVE').text).toBe('સેવ કરો');
  });

  it('a code the chosen language lacks shows English, never the code', async () => {
    const http = TestBed.inject(HttpTestingController);
    void messages.setLanguage('gu');
    answer(http, 'gu', { SAVE: 'સેવ કરો' }); // e.g. an old cached dictionary
    answer(http, 'en', { SAVE: 'Save', NEW_CODE: 'New text' });
    await settle();
    expect(messages.resolve('NEW_CODE').text).toBe('New text');
  });
});
