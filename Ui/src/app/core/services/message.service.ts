import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import {
  ApiMessage,
  ClientMessageBundle,
  ClientMessageItem,
} from '../models/api.model';
import { environment } from '../../../environments/environment';

export interface ToastItem extends ApiMessage {
  id: number;
}

/**
 * The languages of the screen (D9), each named in its own script: the same in every language, so a person who can't
 * read the current one still finds theirs. Printed pages, logs and the command line stay English whatever is chosen.
 */
export const LANGUAGES = [
  { code: 'en', name: 'English' },
  { code: 'hi', name: 'हिन्दी' },
  { code: 'gu', name: 'ગુજરાતી' },
] as const;
export type LanguageCode = (typeof LANGUAGES)[number]['code'];

/**
 * A text of the browser's own (D9), in the chosen language. Before any texts ever arrived (first start, no connection)
 * resolve() has only the bare code: then this English sentence is shown instead, never the code.
 */
export function orEnglish(resolved: ApiMessage, english: Omit<ApiMessage, 'code'>): ApiMessage {
  return resolved.text === resolved.code ? { ...english, code: resolved.code } : resolved;
}

const LANG_KEY = 'cf_lang';
/** A stored or asked-for language we don't have (an old value, a typo) is English. */
export const knownLanguage = (lang: string | null | undefined): LanguageCode =>
  LANGUAGES.find((l) => l.code === lang)?.code ?? 'en';

@Injectable({ providedIn: 'root' })
export class MessageService {
  private readonly http = inject(HttpClient);
  private readonly storagePrefix = 'cf_msgs_';
  private nextToastId = 1;

  /** Remembered per browser (localStorage), not per user: the counter PC has one language for everyone at it. */
  readonly currentLang = signal<LanguageCode>(knownLanguage(readStorage(LANG_KEY)));
  readonly dictionary = signal<Record<string, ClientMessageItem>>({});
  /**
   * The English texts, always: printed bills, estimates and reports are English in every language (D9). Equal to
   * `dictionary` while the screen is English.
   */
  private readonly english = signal<Record<string, ClientMessageItem>>({});
  readonly toasts = signal<ToastItem[]>([]);
  /** The dialog on the screen (MessageHost shows it). Others wait: a second error must not replace an unread one. */
  readonly activeDialog = signal<ApiMessage | null>(null);
  private waitingDialogs: ApiMessage[] = [];
  private readonly toastTimers = new Map<number, ReturnType<typeof setTimeout>>();
  /**
   * Failures whose messages really went to a toast or dialog, by object identity. A WeakSet holds no failure in memory:
   * an entry disappears with its object.
   */
  private readonly shown = new WeakSet<object>();
  /** Only the latest language switch may set the dictionary: answers can come back out of order. */
  private loadNo = 0;

  async init(lang: LanguageCode = this.currentLang()): Promise<void> {
    const no = ++this.loadNo;
    setDocumentLang(lang);
    const cached = this.cached(lang);
    if (cached && no === this.loadNo) this.apply(lang, cached);
    // The server sends English under every missing translation already; English itself is fetched only for the prints.
    const [bundle, english] = await Promise.all([this.fetch(lang), lang === 'en' ? null : this.fetch('en')]);
    if (english) this.english.set(english);
    else if (lang !== 'en' && !Object.keys(this.english()).length) this.english.set(this.cached('en') ?? {});
    if (bundle && no === this.loadNo) this.apply(lang, bundle);
  }

  /**
   * Changes the language in place: no reload, so a half-made bill, the focus and every open form stay as they are. The
   * texts swap when the new ones are there; until then the old language stays on screen (never a bare code).
   */
  async setLanguage(lang: string): Promise<void> {
    const code = knownLanguage(lang);
    this.currentLang.set(code);
    writeStorage(LANG_KEY, code);
    await this.init(code);
  }

  /** A text that is English whatever the screen shows: printed pages (D9). Falls back to the screen text, then the code. */
  resolveEnglish(code: string, params?: Record<string, unknown>): string {
    const entry = this.english()[code] ?? (this.currentLang() === 'en' ? this.dictionary()[code] : undefined);
    return entry ? this.format(entry.text, params) : this.resolve(code, params).text;
  }

  private apply(lang: LanguageCode, messages: Record<string, ClientMessageItem>): void {
    this.dictionary.set(messages);
    if (lang === 'en') this.english.set(messages);
  }

  private cached(lang: string): Record<string, ClientMessageItem> | null {
    const raw = readStorage(`${this.storagePrefix}${lang}`);
    if (!raw) return null;
    try {
      return (JSON.parse(raw) as ClientMessageBundle).messages;
    } catch {
      removeStorage(`${this.storagePrefix}${lang}`);
      return null;
    }
  }

  private async fetch(lang: string): Promise<Record<string, ClientMessageItem> | null> {
    try {
      const res = await firstValueFrom(
        this.http.get<ApiResponseWrapper<ClientMessageBundle>>(`${environment.apiBaseUrl}/common/messages`, { params: { lang } }),
      );
      if (!res.success || !res.data) return null;
      writeStorage(`${this.storagePrefix}${lang}`, JSON.stringify(res.data));
      return res.data.messages;
    } catch {
      return null; // offline at start: the cached texts stay
    }
  }

  resolve(code: string, params?: Record<string, unknown>, field?: string): ApiMessage {
    // The server already puts English under every missing translation; this covers an older cached dictionary.
    const entry = this.dictionary()[code] ?? this.english()[code];
    if (!entry) {
      return {
        code,
        severity: 'ERROR',
        displayType: 'TOAST',
        text: code,
        field,
        params,
      };
    }

    return {
      code,
      severity: entry.severity,
      displayType: entry.displayType,
      title: entry.title,
      text: this.format(entry.text, params),
      field,
      params,
    };
  }

  showCode(code: string, params?: Record<string, unknown>): void {
    this.dispatch(this.resolve(code, params));
  }

  /** True when at least one of the messages is now on the screen. */
  dispatchMany(messages: readonly ApiMessage[]): boolean {
    return messages.map((msg) => this.dispatch(msg)).some(Boolean);
  }

  /** Shows a toast or dialog. False for an INLINE message: only the screen that made the call can show that one. */
  dispatch(msg: ApiMessage): boolean {
    if (msg.displayType === 'DIALOG') {
      const active = this.activeDialog();
      if (!active) this.activeDialog.set(msg);
      else if (![active, ...this.waitingDialogs].some((d) => sameMessage(d, msg))) this.waitingDialogs.push(msg);
      return true;
    }
    if (msg.displayType !== 'TOAST' && msg.displayType !== 'BANNER') return false;

    // The same toast twice in a row stays one toast; its time starts again.
    const last = this.toasts().at(-1);
    const id = last && sameMessage(last, msg) ? last.id : this.nextToastId++;
    if (id !== last?.id) this.toasts.update((list) => [...list, { ...msg, id }]);
    if (msg.severity === 'SUCCESS' || msg.severity === 'INFO') {
      clearTimeout(this.toastTimers.get(id));
      this.toastTimers.set(id, setTimeout(() => this.dismissToast(id), 4000));
    }
    return true;
  }

  /** The interceptor marks a failure here when dispatchMany() showed it. */
  markShown(error: object): void {
    this.shown.add(error);
  }

  /** Has the user already seen why exactly this call failed? */
  wasShown(error: unknown): boolean {
    return typeof error === 'object' && error !== null && this.shown.has(error);
  }

  dismissToast(id: number): void {
    clearTimeout(this.toastTimers.get(id));
    this.toastTimers.delete(id);
    this.toasts.update((list) => list.filter((t) => t.id !== id));
  }

  closeDialog(): void {
    this.activeDialog.set(this.waitingDialogs.shift() ?? null);
  }

  private format(template: string, params?: Record<string, unknown>): string {
    if (!params) return template;
    return template.replace(/\{\{\s*(\w+)\s*\}\}/g, (match, key: string) => {
      const value = params[key];
      return value !== undefined && value !== null ? String(value) : match;
    });
  }
}

const sameMessage = (a: ApiMessage, b: ApiMessage) =>
  a.code === b.code && a.severity === b.severity && (a.title ?? null) === (b.title ?? null) && a.text === b.text;

/** <html lang>: screen readers read the right language, and CSS gives Indic scripts their line height (styles.scss). */
function setDocumentLang(lang: string): void {
  if (typeof document !== 'undefined') document.documentElement.lang = lang;
}

// localStorage can be blocked or full (private window, quota): the app works without it, only nothing is remembered.
function readStorage(key: string): string | null {
  try { return localStorage.getItem(key); } catch { return null; }
}
function writeStorage(key: string, value: string): void {
  try { localStorage.setItem(key, value); } catch { /* not remembered */ }
}
function removeStorage(key: string): void {
  try { localStorage.removeItem(key); } catch { /* nothing to remove */ }
}

interface ApiResponseWrapper<T> {
  success: boolean;
  data: T | null;
}