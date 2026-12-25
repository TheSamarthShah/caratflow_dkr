import { HttpErrorResponse, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, finalize, from, switchMap, throwError } from 'rxjs';
import { SessionService } from '../auth/session.service';
import { NO_SERVER_ANSWER } from '../data/api-error';
import { ApiResponse } from '../models/api.model';
import { LoadingService } from '../services/loading.service';
import { MessageService, orEnglish } from '../services/message.service';
import { BACKGROUND_REQUEST } from './background-request';
import { HANDLES_OWN_MESSAGES } from './handles-own-messages';
import { SKIP_GLOBAL_ERROR } from './skip-global-error';

export { SKIP_GLOBAL_ERROR } from './skip-global-error';

/** Sign-in, refresh and sign-out answer 401 for their own reasons: never retried through a refresh. */
const isAuthCall = (req: HttpRequest<unknown>) => /\/auth\/(login|refresh|logout|options)$/.test(req.url);

/**
 * Every API call: language and access token headers, the loading bar, and the global error dispatch.
 * A 401 while signed in means the access token ran out (or was cut short): the interceptor gets a new one
 * through the refresh cookie and sends the SAME request once more, so a save in progress goes through and
 * the open form never resets. If the refresh fails, the session is over (SessionService returns to sign-in;
 * the form's browser draft keeps the unsaved work). A tab whose browser now belongs to another person gets no refresh
 * at all (SessionService.refresh answers false), so a request is never repeated as somebody else.
 */
export const apiInterceptor: HttpInterceptorFn = (req, next) => {
  if (req.context.get(SKIP_GLOBAL_ERROR)) {
    return next(req);
  }
  const messageService = inject(MessageService);
  const loadingService = inject(LoadingService);
  const session = inject(SessionService);

  const withHeaders = (token: string | null) => {
    const headers: Record<string, string> = { 'Accept-Language': messageService.currentLang() };
    if (token) headers['Authorization'] = `Bearer ${token}`;
    return req.clone({ setHeaders: headers });
  };

  // A background request (nobody is waiting for it) leaves the loading bar alone.
  const loading = !req.context.get(BACKGROUND_REQUEST);
  if (loading) loadingService.start();

  return next(withHeaders(session.accessToken())).pipe(
    catchError((err: unknown) => {
      if (err instanceof HttpErrorResponse && err.status === 401 && session.signedIn() && !isAuthCall(req)) {
        // from(promise) turns the refresh into an Observable; switchMap then replays the request with the new token.
        return from(session.refresh()).pipe(
          switchMap((ok) => (ok ? next(withHeaders(session.accessToken())) : throwError(() => err))),
        );
      }
      return throwError(() => err);
    }),
    catchError((err: HttpErrorResponse) => {
      let apiError: ApiResponse<null>;

      if (err.status === 0) {
        apiError = {
          success: false,
          data: null,
          traceId: NO_SERVER_ANSWER.offline,
          timestamp: new Date().toISOString(),
          messages: [orEnglish(messageService.resolve('NETWORK_ERROR'), {
            severity: 'ERROR', displayType: 'DIALOG', title: 'Connection failed',
            text: 'Unable to reach the CaratFlow server. Check your network connection.',
          })],
        };
      } else if (err.status === 401 && session.tabOwner() && (!session.signedIn() || session.otherUser()) && !isAuthCall(req)) {
        // This tab's sign-in is over or another person is signed in in this browser: say so in words. The screen
        // keeps its work; the banner at the top offers to sign in again.
        apiError = {
          success: false, data: null, traceId: NO_SERVER_ANSWER.http, timestamp: new Date().toISOString(),
          messages: [messageService.resolve('SESSION_NOT_SIGNED_IN')],
        };
      } else if (err.error && typeof err.error === 'object' && 'messages' in err.error) {
        apiError = err.error as ApiResponse<null>;
        // The role changed since sign-in (e.g. demoted): fetch the current permissions so the UI hides the rest.
        if (err.status === 403 && apiError.messages.some((m) => m.code === 'PERMISSION_DENIED')) void session.syncPermissions();
      } else {
        apiError = {
          success: false,
          data: null,
          traceId: NO_SERVER_ANSWER.http,
          timestamp: new Date().toISOString(),
          // Not err.message: Angular's own English sentence with the URL in it. The status says enough.
          messages: [orEnglish(messageService.resolve('HTTP_ERROR', { status: err.status }), {
            severity: 'ERROR', displayType: 'TOAST', text: `The server answered with an error (${err.status}). Try again.`,
          })],
        };
      }

      const failure = { ...apiError, status: err.status };
      // A screen that shows its own messages opts out of the global ones, and of nothing else.
      // markShown: whoever catches this failure can tell "already on the screen" from "nobody has shown it".
      if (!req.context.get(HANDLES_OWN_MESSAGES) && messageService.dispatchMany(apiError.messages)) messageService.markShown(failure);
      return throwError(() => failure);
    }),
    finalize(() => {
      if (loading) loadingService.stop();
    })
  );
};
