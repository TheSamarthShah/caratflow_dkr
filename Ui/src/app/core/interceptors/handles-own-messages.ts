import { HttpContextToken } from '@angular/common/http';

/**
 * Set on a request whose screen shows every message itself (the billing counter): the interceptor then skips the
 * global toast / dialog for its errors. Everything else stays: access token, refresh on 401, loading bar.
 * Not SKIP_GLOBAL_ERROR, which bypasses the whole interceptor, the token included.
 */
export const HANDLES_OWN_MESSAGES = new HttpContextToken<boolean>(() => false);
