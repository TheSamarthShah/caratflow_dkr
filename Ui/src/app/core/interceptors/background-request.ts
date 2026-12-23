import { HttpContextToken } from '@angular/common/http';

/**
 * Set on a request the user did not ask for (e.g. the top bar's rates every 5 minutes): the loading bar does not
 * move for it. Everything else stays: access token, refresh on 401, error handling.
 */
export const BACKGROUND_REQUEST = new HttpContextToken<boolean>(() => false);
