import { HttpContextToken, HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, finalize, throwError } from 'rxjs';
import { ApiResponse } from '../models/api.model';
import { LoadingService } from '../services/loading.service';
import { MessageService } from '../services/message.service';

export const SKIP_GLOBAL_ERROR = new HttpContextToken<boolean>(() => false);

export const apiInterceptor: HttpInterceptorFn = (req, next) => {
    if (req.context.get(SKIP_GLOBAL_ERROR)) {
    return next(req);
  }
  const messageService = inject(MessageService);
  const loadingService = inject(LoadingService);

  const token = localStorage.getItem('cf_token');
  const headers: Record<string, string> = {
    'Accept-Language': messageService.currentLang(),
  };

  if (token) {
    headers['Authorization'] = `Bearer ${token}`;
  }

  loadingService.start();

  return next(req.clone({ setHeaders: headers })).pipe(
    catchError((err: HttpErrorResponse) => {
      let apiError: ApiResponse<null>;

      if (err.status === 0) {
        apiError = {
          success: false,
          data: null,
          traceId: 'CLIENT-OFFLINE',
          timestamp: new Date().toISOString(),
          messages: [
            {
              code: 'NETWORK_ERROR',
              severity: 'ERROR',
              displayType: 'DIALOG',
              title: 'Connection Failed',
              text: 'Unable to reach the CaratFlow server. Check your network connection.',
            },
          ],
        };
      } else if (err.error && typeof err.error === 'object' && 'messages' in err.error) {
        apiError = err.error as ApiResponse<null>;
      } else {
        apiError = {
          success: false,
          data: null,
          traceId: 'HTTP-ERROR',
          timestamp: new Date().toISOString(),
          messages: [
            {
              code: 'HTTP_ERROR',
              severity: 'ERROR',
              displayType: 'TOAST',
              text: err.message || 'An unexpected server error occurred.',
            },
          ],
        };
      }

      messageService.dispatchMany(apiError.messages);
      return throwError(() => apiError);
    }),
    finalize(() => loadingService.stop())
  );
};