import { HttpErrorResponse } from '@angular/common/http';
import { ApiResponse } from '../models/api.model';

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
