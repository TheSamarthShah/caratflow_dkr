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
  readonly activeDialog = signal<ApiMessage | null>(null);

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
          `${environment.apiBaseUrl}/core/messages/client`,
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

  dispatchMany(messages: ApiMessage[]): void {
    for (const msg of messages) {
      this.dispatch(msg);
    }
  }

  dispatch(msg: ApiMessage): void {
    if (msg.displayType === 'DIALOG') {
      this.activeDialog.set(msg);
      return;
    }

    if (msg.displayType === 'TOAST' || msg.displayType === 'BANNER') {
      const id = this.nextToastId++;
      this.toasts.update((list) => [...list, { ...msg, id }]);

      if (msg.severity === 'SUCCESS' || msg.severity === 'INFO') {
        setTimeout(() => this.dismissToast(id), 4000);
      }
    }
    // INLINE messages are handled directly by the calling form via field property
  }

  dismissToast(id: number): void {
    this.toasts.update((list) => list.filter((t) => t.id !== id));
  }

  closeDialog(): void {
    this.activeDialog.set(null);
  }

  private format(template: string, params?: Record<string, unknown>): string {
    if (!params) return template;
    return template.replace(/\{\{\s*(\w+)\s*\}\}/g, (match, key: string) => {
      const value = params[key];
      return value !== undefined && value !== null ? String(value) : match;
    });
  }
}

interface ApiResponseWrapper<T> {
  success: boolean;
  data: T | null;
}