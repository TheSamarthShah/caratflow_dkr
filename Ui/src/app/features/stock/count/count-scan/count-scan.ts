import { DOCUMENT } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, signal, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router, RouterLink } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, formatNumber } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../../core/auth/permissions';
import { SessionService } from '../../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../../core/data/api-failure';
import { branchScopeFromToken } from '../../../../core/data/branch-scope';
import { istTime } from '../../../../core/data/ist-time';
import { MessageService } from '../../../../core/services/message.service';
import { MsgPipe } from '../../../../shared/pipes/msg.pipe';
import { ScanQueue, ScanResult } from '../../../../shared/scan-queue';
import { CountApi, CountDto, OpenCount, ScanAnswer } from '../count-api';
import { CountOutbox } from '../count-outbox';
import { CountSound } from '../count-sound';
import { KeyTiming } from '../key-timing';

export const COUNT_KEYS = { end: 'F9', sound: 'F8', retry: 'Alt+R', cancelCount: 'Alt+X', noted: 'Alt+K' };
/** How often the numbers of the other PCs are fetched. */
export const COUNT_POLL_MS = 15_000;
/** After a lost connection the waiting scans are sent again this often, and at once when the browser is back online. */
export const COUNT_RETRY_MS = 5_000;
/** Someone who may close sees the numbers follow the scans this soon, however fast they come. */
export const COUNT_FOLLOW_MS = 3_000;
const LAST_SCANS = 20;
/** Answers after which sending the same scan again can never help. */
const FINAL = ['STOCK_COUNT_ENDED', 'STOCK_COUNT_NOT_OPEN', 'NOT_FOUND', 'FIELD_REQUIRED', 'VALIDATION_ERROR'];

/** One answered scan as shown: big for the latest, a line for the ones before. */
interface ShownScan { key: string; code: string; good: boolean; text: string; piece: string }

/**
 * The scanning screen of a stock count (D20). It has no id in its address: it works on the branch's one open count, so
 * everybody who may scan can open it from the menu.
 *
 * - The scan box always has the cursor and is free again at once: the scan goes to the outbox (storage) and the shared
 *   ScanQueue sends them one after the other. A lost connection keeps them; they are sent again with the same key.
 * - It says how many were scanned, never how many are expected. The numbers in the last block come from a call the server
 *   refuses to anyone who may not close the count.
 * - Enter never confirms anything here: a scanner sends it after every code. Closing takes F9 twice.
 */
@Component({
  selector: 'app-count-scan',
  imports: [CfBanner, CfStatusBar, MatIcon, MsgPipe, RouterLink],
  templateUrl: './count-scan.html',
  styleUrl: './count-scan.scss',
})
export class CountScan {
  private readonly api = inject(CountApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly document = inject(DOCUMENT);
  private readonly session = inject(SessionService);
  readonly sound = inject(CountSound);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly countKeys = COUNT_KEYS;
  readonly canManage = this.session.can(Permission.stockCountManage);

  readonly outbox = new CountOutbox(branchScopeFromToken(this.session.accessToken()) ?? '', this.session.session()?.fullName ?? '');
  /** Items are scan keys; the scans themselves are in the outbox. */
  readonly queue = new ScanQueue((key) => this.send(key));
  private readonly timing = new KeyTiming();

  readonly count = signal<OpenCount | null>(null);
  readonly loaded = signal(false);
  readonly error = signal<string | null>(null);
  /** The count this screen was on ended on another PC. */
  readonly ended = signal<number | null>(null);
  /** Why scans wait: no connection, or what the server said. Stays during a retry, until one scan has its answer. */
  readonly stopText = signal<string | null>(null);
  /** The latest scan that waits. Shown big instead of the last answer, which belongs to an earlier piece. */
  readonly kept = computed(() => {
    const key = this.stopText() === null ? undefined : this.queue.waiting().at(-1);
    return (key && this.outbox.get(key)?.code.trim()) || null;
  });
  readonly last = signal<readonly ShownScan[]>([]);
  readonly latest = computed(() => this.last()[0] ?? null);
  readonly startedAt = computed(() => istTime(this.count()!.startedAt));

  /** Expected and missing so far: only ever fetched by someone who may close. */
  private readonly live = signal<CountDto | null>(null);
  readonly progress = computed(() => {
    const totals = this.live()?.totals;
    if (!totals || !this.count()) return null;
    const pieces = (outcome: string) => totals.filter((t) => t.outcome === outcome).reduce((n, t) => n + t.pieces, 0);
    return { expected: whole(pieces('FOUND') + pieces('MISSING')), missing: whole(pieces('MISSING')), toCheck: whole(pieces('TO_CHECK')) };
  });
  readonly scanners = computed(() => (this.live()?.scanners ?? []).map((s) => ({ name: s.name, pieces: whole(s.pieces), at: istTime(s.lastAt) })));
  readonly numbers = computed(() => ({ n: whole(this.count()?.scanned ?? 0), mine: whole(this.count()?.scannedByMe ?? 0) }));
  readonly refusedCodes = computed(() => this.outbox.refused().map((s) => s.code.trim()).join(', '));

  /** The panel before closing or cancelling. */
  readonly panel = signal<'close' | 'cancel' | null>(null);
  readonly panelError = signal<string | null>(null);
  readonly ending = signal(false);
  readonly reason = signal('');

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['sound', 'retry', 'end', 'cancelCount']));

  private readonly box = viewChild<ElementRef<HTMLInputElement>>('scan');
  private readonly reasonBox = viewChild<ElementRef<HTMLInputElement>>('reasonBox');
  private retryTimer: ReturnType<typeof setTimeout> | undefined;
  private followTimer: ReturnType<typeof setTimeout> | undefined;
  private gone = false;

  constructor() {
    const destroyRef = inject(DestroyRef);
    const open = computed(() => !!this.count() && !this.ending());
    this.registry.register([
      { id: 'sound', label: 'COUNT_SOUND', shortcut: COUNT_KEYS.sound, enabled: signal(true), run: () => this.sound.toggle() },
      { id: 'retry', label: 'COUNT_SEND_AGAIN', shortcut: COUNT_KEYS.retry, enabled: computed(() => this.queue.stopped() || !!this.error()),
        run: () => { void this.queue.retry(); void this.refresh(); } },
      { id: 'noted', label: 'COUNT_NOTED', shortcut: COUNT_KEYS.noted, enabled: computed(() => this.outbox.refused().length > 0),
        run: () => { this.outbox.forgetRefused(); this.focusBox(); } },
      ...(this.canManage ? [
        { id: 'end', label: 'COUNT_CLOSE', shortcut: COUNT_KEYS.end, enabled: open, run: () => this.end() },
        { id: 'cancelCount', label: 'COUNT_CANCEL', shortcut: COUNT_KEYS.cancelCount, enabled: open, run: () => this.askCancel() },
        { id: 'back', label: 'BILL_BACK', shortcut: this.keys.cancel, enabled: computed(() => !!this.panel() && !this.ending()), run: () => this.back() },
      ] : []),
    ], { destroyRef });

    // Scans this person left behind (a refresh, a lost connection, an expired session): sent first, in their order.
    for (const key of this.outbox.waiting()) void this.queue.push(key);
    void this.refresh();

    const poll = setInterval(() => { if (!this.document.hidden) void this.refresh(); }, COUNT_POLL_MS);
    const online = () => void this.queue.retry();
    const view = this.document.defaultView;
    view?.addEventListener('online', online);
    destroyRef.onDestroy(() => {
      this.gone = true;
      clearInterval(poll);
      clearTimeout(this.retryTimer);
      clearTimeout(this.followTimer);
      view?.removeEventListener('online', online);
      this.queue.clear(); // what waits stays in the outbox
    });
  }

  onKey(event: KeyboardEvent, box: HTMLInputElement) {
    this.timing.key(event);
    if (event.key !== 'Enter') return;
    event.preventDefault();
    const code = box.value;
    box.value = ''; // free for the next piece before anything is sent
    const typed = this.timing.take(code.length);
    const count = this.count();
    if (!code.trim() || !count) return;
    if (this.panel() === 'close') this.back(); // someone is still scanning
    void this.queue.push(this.outbox.add(count.id, code, typed).key);
  }

  /** The cursor always comes back to the box, unless it went to something one can type in or press. */
  onBlur(event: FocusEvent) {
    if (event.relatedTarget || this.panel() === 'cancel') return;
    setTimeout(() => { if (!this.gone && this.document.activeElement === this.document.body) this.focusBox(); });
  }

  /** ScanQueue's handler: one scan at a time. */
  private async send(key: string): Promise<ScanResult> {
    const scan = this.outbox.get(key);
    if (!scan) return 'refused';
    try {
      const answer = await this.api.scan(scan.countId, { scanKey: key, code: scan.code, typed: scan.typed, waitedMs: Math.max(0, Date.now() - scan.at) });
      this.outbox.remove(key);
      this.stopText.set(null);
      if (!this.gone) this.show(key, answer, scan.countId);
      return 'added';
    } catch (error) {
      const failure = failureOf(error);
      const text = failure.messages.map((m) => m.text).join(' ');
      if (!failure.unknown && failure.messages.some((m) => FINAL.includes(m.code))) {
        this.outbox.refuse(key, text);
        this.stopText.set(null);
        if (!this.gone) {
          this.sound.problem();
          void this.refresh();
        }
        return 'refused';
      }
      if (!this.gone) {
        this.stopText.set(serverErrorText(failure) ?? (failure.status === 0 || !text ? this.text('COUNT_NO_CONNECTION') : text));
        // Not an effect on queue.stopped(): a retry that fails at once would set it false and true again before any effect ran.
        clearTimeout(this.retryTimer);
        this.retryTimer = setTimeout(() => void this.queue.retry(), COUNT_RETRY_MS);
      }
      return 'keep';
    }
  }

  private show(key: string, a: ScanAnswer, countId: number) {
    const good = a.answer === 'FOUND' && !a.repeat;
    if (good) this.sound.found();
    else this.sound.problem();
    const answer = this.text(`COUNT_ANSWER_${a.answer}`, { no: a.billNo ?? '', reason: a.removedReason ?? '', category: a.categoryName ?? '' });
    const text = a.repeat
      ? [this.text('COUNT_ANSWER_REPEAT', { by: a.firstBy ?? '', at: a.firstAt ? istTime(a.firstAt) : '' }), ...(a.answer === 'FOUND' ? [] : [answer])].join(' ')
      : answer;
    const piece = [a.categoryName, a.purityCode, a.grossWt === null ? null : `${formatNumber(a.grossWt, 3)} ${this.text('UNIT_G')}`].filter(Boolean).join(' · ');
    this.last.update((list) => [{ key, code: a.code, good, text, piece }, ...list].slice(0, LAST_SCANS));
    if (!a.repeat) {
      this.count.update((c) => (c?.id === countId ? { ...c, scanned: c.scanned + 1, scannedByMe: c.scannedByMe + 1 } : c));
    }
    if (this.canManage) {
      this.followTimer ??= setTimeout(() => {
        this.followTimer = undefined;
        void this.refresh();
      }, COUNT_FOLLOW_MS);
    }
  }

  /** The open count and its numbers. A failed background call changes nothing on the screen once a count is shown. */
  private async refresh(): Promise<void> {
    try {
      const count = await this.api.open();
      if (this.gone) return;
      const before = this.count();
      if (before && before.id !== count?.id) {
        this.ended.set(before.id);
        this.panel.set(null);
        this.live.set(null);
      }
      // Scans answered while this call was on its way are not in its numbers; neither number ever goes down.
      this.count.set(count && before?.id === count.id
        ? { ...count, scanned: Math.max(count.scanned, before.scanned), scannedByMe: Math.max(count.scannedByMe, before.scannedByMe) }
        : count);
      this.error.set(null);
      if (count && before?.id !== count.id) this.focusBox();
      if (count && this.canManage) {
        const live = await this.api.get(count.id, true);
        if (!this.gone && this.count()?.id === count.id) this.live.set(live);
      }
    } catch (error) {
      if (!this.gone && !this.count()) this.error.set(this.failureText(error));
    } finally {
      this.loaded.set(true);
    }
  }

  /** F9: the first press asks, with fresh numbers; the second one closes. A held key repeats, which the registry ignores. */
  private async end(): Promise<void> {
    const how = this.panel();
    const id = this.count()!.id;
    if (!how) {
      this.panelError.set(null);
      this.panel.set('close');
      await this.refresh(); // F9 again before the numbers are there does nothing: this action is still running
      return;
    }
    if (this.queue.busy()) return this.panelError.set(this.text('COUNT_WAITING_FIRST', { n: this.queue.waiting().length }));
    const reason = this.reason().trim();
    if (how === 'cancel' && !reason) {
      this.panelError.set(this.text('STOCK_COUNT_REASON_REQUIRED'));
      this.reasonBox()?.nativeElement.focus();
      return;
    }
    this.ending.set(true);
    this.panelError.set(null);
    try {
      await this.api.end(id, how, how === 'cancel' ? reason : null);
      if (!this.gone) void this.router.navigate(['/stock/counts', id]);
    } catch (error) {
      if (this.gone) return;
      // No answer: it may be closed. Pressing again is safe, and then shows the stored result.
      this.panelError.set(this.failureText(error));
      if (!failureOf(error).unknown) void this.refresh();
    } finally {
      this.ending.set(false);
    }
  }

  private askCancel() {
    this.reason.set('');
    this.panelError.set(null);
    this.panel.set('cancel');
    afterNextRender(() => this.reasonBox()?.nativeElement.focus(), { injector: this.injector });
  }

  private back() {
    this.panel.set(null);
    this.focusBox();
  }

  private focusBox() {
    afterNextRender(() => this.box()?.nativeElement.focus(), { injector: this.injector });
  }

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.unknown || !failure.messages.length
      ? this.text('COUNT_NO_ANSWER') : failure.messages.map((m) => m.text).join(' '));
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}

const whole = (n: number): string => formatNumber(n, 0);
