import { HttpClient, HttpContext, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { clearDrafts } from '@cf/ui/templates';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../../environments/environment';
import { draftScopeFromToken } from '../data/draft-scope';
import { SKIP_GLOBAL_ERROR } from '../interceptors/skip-global-error';
import { ApiResponse } from '../models/api.model';
import { ApiService } from '../services/api.service';
import { PermissionName } from './permissions';

/** What the top bar shows about the signed-in user, and what the UI may offer. Never the password or a token. */
export interface SessionInfo {
  clientCode: string;
  userId: string;
  fullName: string;
  branchName: string;
  role: string;
  /** Permission names (see permissions.ts). For hiding buttons only: the server checks every call itself. */
  permissions: string[];
}

interface LoginResponse extends SessionInfo {
  accessToken: string;
  /** ISO instant when the access token stops working (30 min); renewed before that through the refresh cookie. */
  expiresAt: string;
  branchId: number;
}

/** Display info + "was signed in on this browser" hint, so a reload knows to try the refresh cookie. No token. */
const SESSION_KEY = 'cf_session';
const LAST_LOGIN_KEY = 'cf_last_login'; // client code + login name only, to pre-fill the sign-in form
/** Where older builds kept the access token. Removed at start: tokens no longer touch browser storage. */
const LEGACY_TOKEN_KEY = 'cf_token';
/** Renew this long before the access token expires, so a save never meets an expired token. */
const RENEW_BEFORE_MS = 2 * 60_000;
/** Name of the cross-tab lock: tabs share one refresh cookie, so they must refresh one after the other. */
const REFRESH_LOCK = 'cf-refresh';
/**
 * Waits before retrying a refresh that failed without an answer (offline, 5xx), then 30 s on. A lost response
 * leaves the browser with the replaced cookie, which the server takes back for 60 s only: the first retries
 * must land inside that window.
 */
const RETRY_DELAYS_MS = [5_000, 10_000, 30_000] as const;

/**
 * The signed-in user.
 *
 * - The access token (30 min) lives ONLY in memory: script injection can't lift it from storage, and it is gone
 *   when the tab closes. The refresh token is an HttpOnly cookie the browser sends to /api/auth/* by itself;
 *   no script ever sees it.
 * - A reload (or a new tab) gets its access token from the cookie: `restore()` at app start.
 * - Renewal happens 2 minutes before expiry, and on any 401 (the interceptor retries the request after), so an
 *   open form never notices.
 * - Two tabs: within a tab, concurrent callers share one refresh (`inFlight`); across tabs, `navigator.locks`
 *   (Web Locks API: a lock shared by every tab of this origin) makes refreshes take turns, so the second tab
 *   sends the cookie the first one just received. The server also accepts a just-replaced cookie for 60 s.
 * - A refresh with no answer (offline, lost response) is retried after 5 s, 10 s, then every 30 s.
 * - Signing out ends the session on the server, clears this user's browser drafts and signs out other tabs.
 */
@Injectable({ providedIn: 'root' })
export class SessionService {
  private readonly api = inject(ApiService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);

  private readonly token = signal<string | null>(null);
  private readonly info = signal<SessionInfo | null>(null);
  private renewTimer: ReturnType<typeof setTimeout> | undefined;
  private inFlight: Promise<boolean> | null = null;
  /** Failed refreshes in a row; picks the next wait from RETRY_DELAYS_MS. Reset by a successful one. */
  private failedRefreshes = 0;

  /** The current access token, for the API interceptor and the draft scope. null = signed out. */
  readonly accessToken = this.token.asReadonly();
  /** null when signed out. */
  readonly session = computed(() => (this.token() ? this.info() : null));
  readonly signedIn = computed(() => this.token() !== null);
  private readonly permissions = computed(() => new Set(this.session()?.permissions ?? []));

  /**
   * Does sign-in need a client code? False in single-client mode (D13: one capsule per client), where the API
   * already knows its client. null until the API has answered: the form waits rather than guessing.
   */
  readonly clientCodeRequired = signal<boolean | null>(null);

  constructor() {
    // Signed out in another tab (shared counter PC): sign out here too, at once.
    if (typeof window !== 'undefined') {
      window.addEventListener('storage', (e) => {
        if (e.key === SESSION_KEY && e.newValue === null && this.token()) this.expire();
      });
    }
  }

  /** May the signed-in user do this? Hides UI only; the server decides. */
  can(permission: PermissionName): boolean {
    return this.permissions().has(permission);
  }

  /** App start: a browser that was signed in gets a fresh access token from the refresh cookie. */
  async restore(): Promise<void> {
    removeStorage(LEGACY_TOKEN_KEY);
    if (readStorage(SESSION_KEY) === null) return; // never signed in here: don't send a pointless refresh
    await this.refresh();
  }

  async loadSignInOptions(): Promise<void> {
    try {
      const res = await firstValueFrom(this.api.get<{ clientCodeRequired: boolean }>('auth/options'));
      this.clientCodeRequired.set(res.data?.clientCodeRequired ?? true);
    } catch {
      this.clientCodeRequired.set(true); // API unreachable: show every field; sign-in will report the error
    }
  }

  lastLogin(): { clientCode: string; loginName: string } {
    try {
      const saved = JSON.parse(readStorage(LAST_LOGIN_KEY) ?? '{}') as Partial<Record<'clientCode' | 'loginName', unknown>>;
      const text = (v: unknown) => (typeof v === 'string' ? v : '');
      return { clientCode: text(saved.clientCode), loginName: text(saved.loginName) };
    } catch {
      return { clientCode: '', loginName: '' };
    }
  }

  /**
   * `clientCode` is null in single-client mode. Throws the API envelope on failure (LOGIN_FAILED,
   * CLIENT_SUSPENDED, offline): the caller shows it. The response also sets the refresh cookie.
   */
  async signIn(clientCode: string | null, loginName: string, password: string): Promise<void> {
    const res = await firstValueFrom(this.api.post<LoginResponse>('auth/login', { clientCode, loginName, password }, { ownMessages: true }));
    if (!res.data) throw res;
    this.apply(res.data);
    writeStorage(LAST_LOGIN_KEY, JSON.stringify({ clientCode: clientCode ?? '', loginName }));
  }

  /**
   * After sign-in answered PASSWORD_CHANGE_REQUIRED (a reset): the temporary password once more plus the new
   * one. Signs in with the new password. Throws the API envelope on failure, like signIn().
   */
  async changeExpiredPassword(clientCode: string | null, loginName: string, password: string, newPassword: string): Promise<void> {
    const res = await firstValueFrom(
      this.api.post<LoginResponse>('auth/password/expired', { clientCode, loginName, password, newPassword }, { ownMessages: true }),
    );
    if (!res.data) throw res;
    this.apply(res.data);
    writeStorage(LAST_LOGIN_KEY, JSON.stringify({ clientCode: clientCode ?? '', loginName }));
  }

  /**
   * Change my password. The server ends every other session of this login and gives THIS browser a new
   * session (cookie + access token), applied here. Throws the API envelope (e.g. PASSWORD_CURRENT_WRONG).
   */
  async changePassword(currentPassword: string, newPassword: string): Promise<void> {
    const res = await firstValueFrom(this.api.post<LoginResponse>('auth/password', { currentPassword, newPassword }, { ownMessages: true }));
    if (!res.data) throw res;
    this.apply(res.data);
  }

  /**
   * A new access token from the refresh cookie. Resolves false when there is none (the session is over, or the
   * server can't be reached). Concurrent calls share one request.
   */
  refresh(): Promise<boolean> {
    // ??= assigns only when null: the second caller gets the first caller's promise.
    this.inFlight ??= this.refreshAcrossTabs().finally(() => (this.inFlight = null));
    return this.inFlight;
  }

  /** After a 403 PERMISSION_DENIED: the role may have changed since sign-in; take the current permissions. */
  async syncPermissions(): Promise<void> {
    const token = this.token();
    if (!token) return;
    try {
      const res = await firstValueFrom(this.http.get<ApiResponse<{ role: string; permissions: string[] }>>(
        `${environment.apiBaseUrl}/session/me`,
        { headers: { Authorization: `Bearer ${token}` }, context: new HttpContext().set(SKIP_GLOBAL_ERROR, true) },
      ));
      const current = this.info();
      if (res.data && current && this.token() === token) {
        const info = { ...current, role: res.data.role, permissions: res.data.permissions };
        this.info.set(info);
        writeStorage(SESSION_KEY, JSON.stringify(info));
      }
    } catch {
      /* the next refresh brings them anyway */
    }
  }

  async signOut(): Promise<void> {
    const scope = draftScopeFromToken(this.token());
    if (scope) clearDrafts(scope);
    this.clear();
    try {
      // Ends the session on the server: the cookie stops working even if someone copied it.
      await firstValueFrom(this.http.post(`${environment.apiBaseUrl}/auth/logout`, null, authCallOptions()));
    } catch {
      /* offline: the session still ends at its idle timeout; the browser already forgot it */
    }
  }

  private async refreshAcrossTabs(): Promise<boolean> {
    const locks = typeof navigator !== 'undefined' ? navigator.locks : undefined;
    return locks ? locks.request(REFRESH_LOCK, () => this.refreshNow()) : this.refreshNow();
  }

  private async refreshNow(): Promise<boolean> {
    try {
      const res = await firstValueFrom(
        this.http.post<ApiResponse<LoginResponse>>(`${environment.apiBaseUrl}/auth/refresh`, null, authCallOptions()),
      );
      if (!res.data) throw res;
      this.apply(res.data);
      return true;
    } catch (err) {
      // 401/403: the session is over (signed out elsewhere, revoked, expired, disabled). Anything else (offline,
      // server error) is not the user's fault: keep the session and try again shortly.
      const status = err instanceof HttpErrorResponse ? err.status : 0;
      if (status === 401 || status === 403) this.expire();
      else if (this.token()) this.scheduleRetry();
      return false;
    }
  }

  private apply(data: LoginResponse): void {
    const info: SessionInfo = {
      clientCode: data.clientCode, userId: data.userId, fullName: data.fullName,
      branchName: data.branchName, role: data.role, permissions: data.permissions ?? [],
    };
    this.token.set(data.accessToken);
    this.info.set(info);
    writeStorage(SESSION_KEY, JSON.stringify(info));
    this.failedRefreshes = 0;
    this.scheduleRenewal(Date.parse(data.expiresAt));
  }

  private scheduleRetry(): void {
    clearTimeout(this.renewTimer);
    const wait = RETRY_DELAYS_MS[Math.min(this.failedRefreshes, RETRY_DELAYS_MS.length - 1)];
    this.failedRefreshes++;
    this.renewTimer = setTimeout(() => void this.refresh(), wait);
  }

  private scheduleRenewal(expiresAtMs: number): void {
    clearTimeout(this.renewTimer);
    const wait = Math.max(5_000, expiresAtMs - Date.now() - RENEW_BEFORE_MS);
    this.renewTimer = setTimeout(() => void this.refresh(), wait);
  }

  /** The session ended without the user asking: back to sign-in, and back to this screen after. Drafts stay. */
  private expire(): void {
    const wasSignedIn = this.token() !== null;
    this.clear();
    if (wasSignedIn) void this.router.navigate(['/'], { queryParams: { next: this.router.url } });
  }

  private clear(): void {
    clearTimeout(this.renewTimer);
    this.failedRefreshes = 0;
    this.token.set(null);
    this.info.set(null);
    removeStorage(SESSION_KEY);
  }
}

/** Refresh and sign-out: the header the API requires (CSRF guard), the cookie, and no global error toast. */
function authCallOptions() {
  return {
    headers: { 'X-CF-Refresh': '1' },
    withCredentials: true, // same origin already sends the cookie; this also covers a cross-origin dev setup
    context: new HttpContext().set(SKIP_GLOBAL_ERROR, true),
  };
}

// localStorage can be blocked or full: every access is guarded.
function readStorage(key: string): string | null {
  try { return localStorage.getItem(key); } catch { return null; }
}
function writeStorage(key: string, value: string): void {
  try { localStorage.setItem(key, value); } catch { /* the session still works, only the reload hint is lost */ }
}
function removeStorage(key: string): void {
  try { localStorage.removeItem(key); } catch { /* nothing to remove */ }
}
