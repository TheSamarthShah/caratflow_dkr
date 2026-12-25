import { ErrorHandler, Injectable, inject } from '@angular/core';
import { ClientLogService } from '../services/client-log.service';
import { NewVersionNotice } from '../services/new-version-notice';

/**
 * Every error Angular does not handle itself (also unhandled promise rejections, through
 * provideBrowserGlobalErrorListeners). Three rules:
 * - a screen that could not be loaded (new version installed) shows the Reload notice, is not logged as a bug and never
 *   reloads by itself;
 * - the same error in a loop is sent and shown once (ClientLogService keeps what it has sent);
 * - an error while handling an error is never handled again (no loop): it only goes to the browser console.
 */
@Injectable()
export class GlobalClientErrorHandler implements ErrorHandler {
  private readonly clientLogs = inject(ClientLogService);
  private readonly newVersion = inject(NewVersionNotice);
  private handling = false;

  handleError(error: unknown): void {
    if (this.handling) {
      this.consoleOnly(error);
      return;
    }
    this.handling = true;
    try {
      const unwrapped = this.unwrapRejection(error);
      if (this.newVersion.report(unwrapped)) return;
      // ClientLogService itself leaves out a failure the user has already seen, and one it has already sent.
      this.clientLogs.logError(unwrapped, 'GlobalErrorHandler', true);
    } catch (inner) {
      this.consoleOnly(inner);
    } finally {
      this.handling = false;
    }
  }

  private consoleOnly(error: unknown): void {
    try {
      this.clientLogs.writeToConsole('[GlobalErrorHandler]', error); // the browser's own console.error, never the hooked one
    } catch {
      /* nothing more can be done safely */
    }
  }

  private unwrapRejection(error: unknown): unknown {
    if (error && typeof error === 'object' && 'rejection' in error) {
      return (error as { rejection: unknown }).rejection;
    }
    return error;
  }
}
