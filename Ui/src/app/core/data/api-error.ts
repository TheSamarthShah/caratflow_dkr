import { HttpErrorResponse } from '@angular/common/http';
import { ApiResponse } from '../models/api.model';

/** Trace ids of the envelopes the interceptor makes itself, when our API did not answer (offline, a proxy's error page). */
export const NO_SERVER_ANSWER = { offline: 'CLIENT-OFFLINE', http: 'HTTP-ERROR' } as const;

/** Our API answered this failure, so it is in the server's own log. */
export function isServerAnswer(error: unknown): boolean {
  const response = apiResponseOf(error);
  return !!response && !(Object.values(NO_SERVER_ANSWER) as string[]).includes(response.traceId);
}

/**
 * The envelope of a failed call, whether the interceptor already unwrapped it or it still sits in an
 * HttpErrorResponse. Null for failures without one (offline, a proxy's HTML error page).
 */
export function apiResponseOf(error: unknown): ApiResponse<unknown> | null {
  if (isApiResponse(error)) return error;
  if (error instanceof HttpErrorResponse && isApiResponse(error.error)) return error.error;
  return null;
}

function isApiResponse(value: unknown): value is ApiResponse<unknown> {
  return typeof value === 'object' && value !== null && Array.isArray((value as ApiResponse<unknown>).messages);
}
