import { HttpClient, HttpContext } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { environment } from '../../../environments/environment';
import { isServerAnswer } from '../data/api-error';
import { SKIP_GLOBAL_ERROR } from '../interceptors/skip-global-error';
import { ApiResponse } from '../models/api.model';
import { MessageService } from './message.service';

const MESSAGE_MAX = 1000;
const STACK_MAX = 4000;

@Injectable({ providedIn: 'root' })
export class ClientLogService {
  private readonly http = inject(HttpClient);
  private readonly messageService = inject(MessageService);

  // Keep native reference so local console output never re-triggers our wrapper
  private readonly nativeConsoleError = console.error.bind(console);
  private readonly recentErrors = new Map<string, number>();
  private readonly dedupeWindowMs = 10_000;
  private isConsoleHooked = false;
  private isHandlingConsole = false;

  constructor() {
    this.installConsoleInterceptor();
  }

  installConsoleInterceptor(): void {
    if (this.isConsoleHooked) return;
    this.isConsoleHooked = true;

    console.error = (...args: unknown[]) => {
      // 1. Always preserve normal browser console output
      this.nativeConsoleError(...args);

      // 2. Prevent re-entrancy loops
      if (this.isHandlingConsole || args.length === 0) return;

      // 3. Skip normalized API errors already logged by backend GlobalExceptionHandler
      if (args.some((arg) => this.isHandledApiError(arg))) return;

      this.isHandlingConsole = true;
      try {
        const primaryError = args.find((arg) => arg instanceof Error);
        const formattedMessage = args.map((arg) => this.stringifyArg(arg)).join(' | ');
        const stack = primaryError?.stack ?? new Error().stack;

        // Log to backend NLog silently (notifyUser = false so console warnings don't pop blocking modals)
        this.logPayload(formattedMessage, stack, 'ConsoleError', false);
      } finally {
        this.isHandlingConsole = false;
      }
    };
  }

  /**
   * Logs an error and tells the user ("Application Error" with a reference). Not twice: when the user has already
   * seen why exactly this call failed (MessageService.wasShown), there is no second dialog. That is never guessed
   * from the error's shape, because an INLINE message or a call with HANDLES_OWN_MESSAGES was not shown globally.
   */
  logError(error: unknown, context = 'UnhandledException', notifyUser = true): void {
    const shown = this.messageService.wasShown(error);
    if (shown && isServerAnswer(error)) return; // seen by the user, and logged by the server itself
    const { message, stack } = this.extractDetails(error);
    const clientTraceId = this.logPayload(message, stack, context, notifyUser && !shown);

    if (clientTraceId) {
      this.nativeConsoleError(`[${clientTraceId}]`, error);
    }
  }

  private logPayload(
    message: string,
    stack: string | undefined,
    context: string,
    notifyUser: boolean
  ): string | null {
    const now = Date.now();
    const lastSeen = this.recentErrors.get(message);
    if (lastSeen && now - lastSeen < this.dedupeWindowMs) {
      return null;
    }
    this.recentErrors.set(message, now);

    const clientTraceId = `CF-UI-${crypto.randomUUID().replace(/-/g, '').slice(0, 8).toUpperCase()}`;

    this.http
      .post(
        `${environment.apiBaseUrl}/common/client-log`,
        {
          clientTraceId,
          // Short, and no query string or fragment (search text, a customer's name). The server cuts and masks again.
          message: message.slice(0, MESSAGE_MAX),
          stackTrace: stack?.slice(0, STACK_MAX),
          url: `${location.origin}${location.pathname}`,
          context,
        },
        { context: new HttpContext().set(SKIP_GLOBAL_ERROR, true) }
      )
      .subscribe({ error: () => { /* Drop silently if server is unreachable */ } });

    if (notifyUser) {
      this.messageService.dispatch({
        code: 'CLIENT_ERROR',
        severity: 'ERROR',
        displayType: 'DIALOG',
        title: 'Application Error',
        text: `Something went wrong on this screen. Reference ID: ${clientTraceId}`,
      });
    }

    return clientTraceId;
  }

  private isHandledApiError(val: unknown): val is ApiResponse<unknown> {
    return (
      typeof val === 'object' &&
      val !== null &&
      'success' in val &&
      'traceId' in val &&
      'messages' in val
    );
  }

  /** Never the contents of an object: it may be a customer, a bill or a token. Only what kind of thing it was. */
  private stringifyArg(arg: unknown): string {
    if (arg instanceof Error) return arg.message || arg.name;
    if (typeof arg === 'string') return arg;
    if (arg === null || typeof arg !== 'object') return String(arg);
    return `[${(arg as object).constructor?.name || 'Object'}]`;
  }

  private extractDetails(error: unknown): { message: string; stack?: string } {
    if (error instanceof Error) {
      return { message: error.message || error.name, stack: error.stack };
    }
    if (this.isHandledApiError(error)) {
      const codes = error.messages.map((m) => m.code).join(', ');
      return { message: `API call failed (${error.status ?? 'no status'}, ${error.traceId}): ${codes}` };
    }
    return { message: this.stringifyArg(error) };
  }
}