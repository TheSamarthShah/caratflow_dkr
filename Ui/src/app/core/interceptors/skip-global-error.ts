import { HttpContextToken } from '@angular/common/http';

/**
 * Set on a request to bypass the API interceptor entirely (no auth header, no global error toast, no retry).
 * Its own file so SessionService (refresh, sign-out) and the interceptor don't import each other.
 */
export const SKIP_GLOBAL_ERROR = new HttpContextToken<boolean>(() => false);
