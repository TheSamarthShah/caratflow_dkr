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

@Injectable({ providedIn: 'root' })
export class MessageService {
  private readonly http = inject(HttpClient);
  private readonly storagePrefix = 'cf_msgs_';
  private nextToastId = 1;

  readonly currentLang = signal<string>(localStorage.getItem('cf_lang') ?? 'en');
  readonly dictionary = signal<Record<string, ClientMessageItem>>({});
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

  async init(lang = this.currentLang()): Promise<void> {
    const cachedRaw = localStorage.getItem(`${this.storagePrefix}${lang}`);
    if (cachedRaw) {
      try {
        const cached = JSON.parse(cachedRaw) as ClientMessageBundle;
        this.dictionary.set(cached.messages);
      } catch {
        localStorage.removeItem(`${this.storagePrefix}${lang}`);
      }
    }

    try {
      const res = await firstValueFrom(
        this.http.get<ApiResponseWrapper<ClientMessageBundle>>(
          `${environment.apiBaseUrl}/common/messages`,
          { params: { lang } }
        )
      );
      if (res.success && res.data) {
        this.dictionary.set(res.data.messages);
        localStorage.setItem(`${this.storagePrefix}${lang}`, JSON.stringify(res.data));
      }
    } catch {
      // Falls back to cached dictionary if offline during boot
    }
  }

  async setLanguage(lang: string): Promise<void> {
    this.currentLang.set(lang);
    localStorage.setItem('cf_lang', lang);
    await this.init(lang);
  }

  resolve(code: string, params?: Record<string, unknown>, field?: string): ApiMessage {
    const entry = this.dictionary()[code];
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

interface ApiResponseWrapper<T> {
  success: boolean;
  data: T | null;
}