import { HttpClient, HttpContext } from '@angular/common/http';
import { DOCUMENT, DestroyRef, Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../../environments/environment';
import { Permission } from '../auth/permissions';
import { SessionService } from '../auth/session.service';
import { BACKGROUND_REQUEST } from '../interceptors/background-request';
import { HANDLES_OWN_MESSAGES } from '../interceptors/handles-own-messages';
import { ApiResponse } from '../models/api.model';

/** One purity of the top bar (C# TopBarRate): the SELLING rate per gram in force now, or null. */
export interface TopBarRate {
  purityCode: string;
  purityName: string;
  metalType: string;
  ratePerGram: number | null;
  effectiveFrom: string | null;
  /** It took effect on today's Indian calendar day (decided by the server). */
  startedToday: boolean;
}

/** GET rates/current: the rates and the server time they were read at. */
export interface CurrentRates {
  at: string;
  rates: TopBarRate[];
}

/**
 * Today's rates for the top bar (M3). Display only: a bill never reads them; its prices always come from the
 * server. Loaded when someone who may see rates signs in, then again every 5 minutes while the page is visible,
 * when the window gets the focus, and after a rate was saved (`refresh()`). No push channel (no SignalR): a rate
 * entered at another counter shows here within 5 minutes, or at once when the cashier comes back to this window.
 * A failed refresh keeps the last numbers and sets `stale`, so the top bar can show how old they are.
 */
@Injectable({ providedIn: 'root' })
export class TodayRates {
  static readonly REFRESH_MS = 5 * 60_000;

  private readonly http = inject(HttpClient);
  private readonly session = inject(SessionService);
  private readonly document = inject(DOCUMENT);

  /** Who sees what: a new user or branch starts from nothing (never another branch's numbers). Null: no rates. */
  private readonly scope = computed(() => {
    const s = this.session.session();
    return s && this.session.can(Permission.ratesView) ? `${s.clientCode}|${s.userId}|${s.branchName}` : null;
  });
  readonly enabled = computed(() => this.scope() !== null);

  readonly current = signal<CurrentRates | null>(null);
  /** The last refresh failed: what is shown is from `current().at`. */
  readonly stale = signal(false);

  /** Counts loads: only the newest answer is used (an older one may arrive after a newer). */
  private generation = 0;
  private timer: ReturnType<typeof setInterval> | null = null;
  private readonly onFocus = () => void this.refresh();

  constructor() {
    // effect: runs again whenever `scope` changes (sign-in, sign-out, another user or branch).
    effect(() => {
      const scope = this.scope();
      untracked(() => {
        this.stop();
        if (scope !== null) this.start();
      });
    });
    inject(DestroyRef).onDestroy(() => this.stop());
  }

  /** Loads the rates now, e.g. after a rate was saved. An answer that comes after a newer load is dropped. */
  async refresh(): Promise<void> {
    if (!this.enabled()) return;
    const mine = ++this.generation;
    try {
      const res = await firstValueFrom(this.http.get<ApiResponse<CurrentRates>>(`${environment.apiBaseUrl}/rates/current`, {
        // Its own messages (none: a failure only marks the numbers as old), and no loading bar every 5 minutes.
        context: new HttpContext().set(HANDLES_OWN_MESSAGES, true).set(BACKGROUND_REQUEST, true),
      }));
      if (mine !== this.generation) return;
      this.current.set(res.data);
      this.stale.set(false);
    } catch {
      if (mine === this.generation) this.stale.set(true);
    }
  }

  private start() {
    void this.refresh();
    const win = this.document.defaultView;
    this.timer = setInterval(() => {
      if (this.document.visibilityState !== 'hidden') void this.refresh();
    }, TodayRates.REFRESH_MS);
    win?.addEventListener('focus', this.onFocus);
  }

  private stop() {
    if (this.timer !== null) clearInterval(this.timer);
    this.timer = null;
    this.document.defaultView?.removeEventListener('focus', this.onFocus);
    this.generation++; // an answer on its way belongs to the previous user or branch
    this.current.set(null);
    this.stale.set(false);
  }
}
