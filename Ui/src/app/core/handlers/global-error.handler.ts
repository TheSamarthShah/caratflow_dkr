import { ErrorHandler, Injectable, inject } from '@angular/core';
import { ClientLogService } from '../services/client-log.service';

@Injectable()
export class GlobalClientErrorHandler implements ErrorHandler {
  private readonly clientLogs = inject(ClientLogService);

  handleError(error: unknown): void {
    // ClientLogService itself leaves out a failure the user has already seen.
    this.clientLogs.logError(this.unwrapRejection(error), 'GlobalErrorHandler', true);
  }

  private unwrapRejection(error: unknown): unknown {
    if (error && typeof error === 'object' && 'rejection' in error) {
      return (error as { rejection: unknown }).rejection;
    }
    return error;
  }
}
