import { HttpClient, HttpContext } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { MessageService } from './message.service';
import { SKIP_GLOBAL_ERROR } from './api.interceptor';

@Injectable({ providedIn: 'root' })
export class ClientLogService {
  private readonly http = inject(HttpClient);
  private readonly messageService = inject(MessageService);
  private readonly recentErrors = new Map<string, number>();
  private readonly dedupeWindowMs = 10_000;

  logError(error: unknown, context = 'UnhandledException', notifyUser = true): void {
    const { message, stack } = this.extractDetails(error);

    // 1. Deduplicate rapid repeat errors (e.g., inside reactive effects or loops)
    const now = Date.now();
    const lastSeen = this.recentErrors.get(message);
    if (lastSeen && now - lastSeen < this.dedupeWindowMs) {
      return;
    }
    this.recentErrors.set(message, now);

    const clientTraceId = `CF-UI-${crypto.randomUUID().replace(/-/g, '').slice(0, 8).toUpperCase()}`;

    // 2. Always keep local dev console output intact
    console.error(`[${clientTraceId}]`, error);

    // 3. Ship silently to backend NLog file
    this.http
      .post(
        `environment.apiBaseUrl/common/client`,
        {
          clientTraceId,
          message,
          stackTrace: stack,
          url: window.location.href,
          userAgent: navigator.userAgent,
          context,
        },
        { context: new HttpContext().set(SKIP_GLOBAL_ERROR, true) }
      )
      .subscribe({ error: () => { /* Drop silently if server is unreachable */ } });

    // 4. Inform the user with the reference ID
    if (notifyUser) {
      this.messageService.dispatch({
        code: 'CLIENT_ERROR',
        severity: 'ERROR',
        displayType: 'DIALOG',
        title: 'Application Error',
        text: `Something went wrong on this screen. Reference ID: ${clientTraceId}`,
      });
    }
  }

  private extractDetails(error: unknown): { message: string; stack?: string } {
    if (error instanceof Error) {
      return { message: error.message || error.name, stack: error.stack };
    }
    if (typeof error === 'string') {
      return { message: error };
    }
    try {
      return { message: JSON.stringify(error) };
    } catch {
      return { message: String(error) };
    }
  }
}