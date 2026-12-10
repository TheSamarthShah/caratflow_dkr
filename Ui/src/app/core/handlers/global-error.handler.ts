import { ErrorHandler, Injectable, inject } from '@angular/core';
import { ApiResponse } from '../models/api.model';
import { ClientLogService } from '../services/client-log.service';

@Injectable()
export class GlobalClientErrorHandler implements ErrorHandler {
  private readonly clientLogs = inject(ClientLogService);

  handleError(error: unknown): void {
    const unwrapped = this.unwrapRejection(error);

    // Skip normalized ApiResponse errors already logged & displayed by apiInterceptor
    if (this.isHandledApiError(unwrapped)) {
      return;
    }

    this.clientLogs.logError(unwrapped, 'GlobalErrorHandler', true);
  }

  private unwrapRejection(error: unknown): unknown {
    if (error && typeof error === 'object' && 'rejection' in error) {
      return (error as { rejection: unknown }).rejection;
    }
    return error;
  }

  private isHandledApiError(err: unknown): err is ApiResponse<unknown> {
    return (
      typeof err === 'object' &&
      err !== null &&
      'success' in err &&
      'traceId' in err &&
      'messages' in err
    );
  }
}