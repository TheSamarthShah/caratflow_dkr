import { Injectable, computed, inject, signal } from '@angular/core';
import { clearDrafts } from '@cf/ui/templates';
import { firstValueFrom } from 'rxjs';
import { draftScopeFromToken } from '../data/draft-scope';
import { ApiService } from '../services/api.service';

/** What the top bar shows about the signed-in user. Never the password. */
export interface SessionInfo {
  clientCode: string;
  userId: string;
  fullName: string;
  branchName: string;
  /** ISO instant; after it the token is useless and the user signs in again. */
  expiresAt: string;
}

interface LoginResponse extends SessionInfo {
  accessToken: string;
  branchId: number;
}

const TOKEN_KEY = 'cf_token'; // read by the API interceptor and the draft scope
const SESSION_KEY = 'cf_session';
const LAST_LOGIN_KEY = 'cf_last_login'; // client code + login name only, to pre-fill the sign-in form

/**
 * The signed-in user. A JWT in localStorage (as the interceptor already expects) plus display info.
 * Signing out also clears this user's browser drafts, so the next person at the counter never sees them.
 */
@Injectable({ providedIn: 'root' })
export class SessionService {
  private readonly api = inject(ApiService);
  private readonly info = signal<SessionInfo | null>(readSession());

  /** null when signed out or the token has expired. */
  readonly session = computed(() => {
    const s = this.info();
    return s && Date.parse(s.expiresAt) > Date.now() && readStorage(TOKEN_KEY) ? s : null;
  });
  readonly signedIn = computed(() => this.session() !== null);

  /**
   * Does sign-in need a client code? False in single-client mode (D13: one capsule per client), where the API
   * already knows its client. null until the API has answered: the form waits rather than guessing.
   */
  readonly clientCodeRequired = signal<boolean | null>(null);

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
   * CLIENT_SUSPENDED, offline): the caller shows it.
   */
  async signIn(clientCode: string | null, loginName: string, password: string): Promise<void> {
    const res = await firstValueFrom(this.api.post<LoginResponse>('auth/login', { clientCode, loginName, password }));
    const data = res.data;
    if (!data) throw res;
    const { accessToken, ...rest } = data;
    const info: SessionInfo = {
      clientCode: rest.clientCode, userId: rest.userId, fullName: rest.fullName,
      branchName: rest.branchName, expiresAt: rest.expiresAt,
    };
    writeStorage(TOKEN_KEY, accessToken);
    writeStorage(SESSION_KEY, JSON.stringify(info));
    writeStorage(LAST_LOGIN_KEY, JSON.stringify({ clientCode: clientCode ?? '', loginName }));
    this.info.set(info);
  }

  signOut(): void {
    const scope = draftScopeFromToken(readStorage(TOKEN_KEY));
    if (scope) clearDrafts(scope);
    removeStorage(TOKEN_KEY);
    removeStorage(SESSION_KEY);
    this.info.set(null);
  }
}

// localStorage can be blocked or full: every access is guarded, a failure just means "signed out".
function readStorage(key: string): string | null {
  try { return localStorage.getItem(key); } catch { return null; }
}
function writeStorage(key: string, value: string): void {
  try { localStorage.setItem(key, value); } catch { /* the session then lasts until reload */ }
}
function removeStorage(key: string): void {
  try { localStorage.removeItem(key); } catch { /* nothing to remove */ }
}
function readSession(): SessionInfo | null {
  try {
    const raw = readStorage(SESSION_KEY);
    return raw ? (JSON.parse(raw) as SessionInfo) : null;
  } catch {
    return null;
  }
}
