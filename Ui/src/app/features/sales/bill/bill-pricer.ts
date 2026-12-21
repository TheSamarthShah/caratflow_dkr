import { computed, DestroyRef, effect, inject, PendingTasks, signal, untracked } from '@angular/core';
import { Observable, Subscription } from 'rxjs';
import { ApiFailure, failureOf } from '../sales-api';
import { InvoiceResponse, PriceInput, RowIndex } from './bill-model';

/** Wait this long after the last keystroke. A scan, Enter or a removed line skips the wait (now()). */
export const PRICE_DEBOUNCE_MS = 250;

interface PricerOptions {
  input: () => PriceInput | null;
  calculate: (body: PriceInput['body']) => Observable<InvoiceResponse>;
  onPriced: (response: InvoiceResponse, index: RowIndex) => void;
  onFailed: (failure: ApiFailure, index: RowIndex) => void;
}

/**
 * Keeps the price on the screen in step with the bill. Everything compares ONE key, the exact request:
 * `fresh` is true only while the last answer belongs to what is on the screen now. So a price is "pending" from the
 * very change that made it old (not from the moment a request starts), and an older answer can never pass as new.
 * Create it in an injection context.
 */
export class BillPricer {
  private readonly tasks = inject(PendingTasks);
  /** Raised to price the same bill again (a rate changed on the server). */
  private readonly round = signal(0);
  private readonly input: () => PriceInput | null;
  private readonly key: () => string | null;
  private readonly outcome = signal<{ key: string; failure: ApiFailure | null } | null>(null);
  private readonly current = computed(() => {
    const key = this.key();
    const outcome = this.outcome();
    return key !== null && outcome?.key === key ? outcome : null;
  });

  /** The last answer that was applied. Shown greyed out while it is not `fresh`. */
  readonly answer = signal<{ response: InvoiceResponse; index: RowIndex } | null>(null);
  readonly pending = computed(() => this.key() !== null && !this.current());
  readonly failure = computed(() => this.current()?.failure ?? null);
  readonly fresh = computed(() => !!this.current() && !this.current()!.failure);

  private urgent = false;
  private send: (() => void) | null = null;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private request: Subscription | undefined;
  private release: (() => void) | undefined;
  private waiters: (() => void)[] = [];

  constructor(private readonly options: PricerOptions) {
    this.input = computed(() => options.input());
    this.key = computed(() => {
      const input = this.input();
      return input && JSON.stringify([this.round(), input.body, input.index]);
    });
    effect(() => {
      const key = this.key();
      untracked(() => this.schedule(key));
    });
    inject(DestroyRef).onDestroy(() => this.stop());
  }

  /** Don't wait for more typing: price the current (or the very next) change at once. */
  now(): void {
    if (this.send) this.send();
    else this.urgent = true;
  }

  /** Price the same bill again: its rates changed on the server, or the last call had no answer. */
  refresh(): void {
    this.urgent = true;
    this.round.update((n) => n + 1);
  }

  /** Another bill: forget the old price. */
  reset(): void {
    this.answer.set(null);
    this.outcome.set(null);
  }

  /** Resolves when nothing is pending: priced, refused, or nothing to price. */
  settled(): Promise<void> {
    if (!untracked(this.pending)) return Promise.resolve();
    this.now();
    return new Promise((resolve) => this.waiters.push(resolve));
  }

  private schedule(key: string | null): void {
    this.stop();
    if (key === null || this.outcome()?.key === key) {
      this.done();
      return;
    }
    // PendingTasks: whenStable() (specs) counts the debounce and the request as work in flight.
    this.release = this.tasks.add();
    const send = () => {
      clearTimeout(this.timer);
      this.send = null;
      this.call(key, this.input()!);
    };
    this.send = send;
    if (this.urgent) send();
    else this.timer = setTimeout(send, PRICE_DEBOUNCE_MS);
    this.urgent = false;
  }

  private call(key: string, { body, index }: PriceInput): void {
    const finish = (failure: ApiFailure | null, apply: () => void) => {
      // The bill changed while this answer was on its way: it is about an older bill. The effect asks again.
      if (untracked(this.key) !== key) return;
      this.outcome.set({ key, failure });
      apply();
      this.done();
    };
    this.request = this.options.calculate(body).subscribe({
      next: (response) => finish(null, () => {
        this.answer.set({ response, index });
        this.options.onPriced(response, index);
      }),
      error: (error: unknown) => {
        const failure = failureOf(error);
        finish(failure, () => this.options.onFailed(failure, index));
      },
    });
  }

  private done(): void {
    this.release?.();
    this.release = undefined;
    this.waiters.splice(0).forEach((resolve) => resolve());
  }

  /** Unsubscribing also cancels the HTTP request, so a fast scanner doesn't pile up work on the server. */
  private stop(): void {
    clearTimeout(this.timer);
    this.send = null;
    this.request?.unsubscribe();
    this.release?.();
    this.release = undefined;
  }
}
