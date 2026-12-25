import { DOCUMENT } from '@angular/common';
import { typeLatin } from '../../../../shared/latin-keys';
import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router, RouterLink } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, formatNumber } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { Permission } from '../../../../core/auth/permissions';
import { SessionService } from '../../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../../core/data/api-failure';
import { branchScopeFromToken } from '../../../../core/data/branch-scope';
import { istTime } from '../../../../core/data/ist-time';
import { MessageService } from '../../../../core/services/message.service';
import { MsgPipe } from '../../../../shared/pipes/msg.pipe';
import { ScanOutcome, ScanQueue, ScanResult } from '../../../../shared/scan-queue';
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
/** Leaving waits this long for the last answers, then asks. */
export const COUNT_LEAVE_WAIT_MS = 3_000;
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
 * - Text in the box is never ignored (docs/cf-ui-design.md 6b): Enter, Tab, Add, leaving the box, F9, Alt+X and leaving
 *   the screen all send it, through sendText(). An ignored number would come out as a missing piece.
 * - Enter never confirms anything here: a scanner sends it after every code. Closing takes F9 twice.
 */
@Component({
  selector: 'app-count-scan',
  imports: [CfBanner, CfStatusBar, MatIcon, MsgPipe, RouterLink],
  templateUrl: './count-scan.html',
  styleUrl: './count-scan.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)', '(window:pagehide)': 'sendText()' },
})
export class CountScan {
  private readonly api = inject(CountApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly confirm = inject(CfConfirm);
  private readonly document = inject(DOCUMENT);
  private readonly session = inject(SessionService);
  readonly sound = inject(CountSound);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly countKeys = COUNT_KEYS;
  readonly canManage = this.session.can(Permission.stockCountManage);

  /** Who scans here (`{client}:{user}:{branch}`): the scans are only ever sent with this person's own token. */
  private readonly person = branchScopeFromToken(this.session.accessToken()) ?? '';
  readonly outbox = new CountOutbox(this.person, this.session.session()?.fullName ?? '');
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
  /** F9 found text in the box and sent it instead of closing: what to do next. */
  readonly notice = signal<{ good: boolean; text: string } | null>(null);
  readonly reason = signal('');

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['sound', 'retry', 'end', 'cancelCount']));

  private readonly box = viewChild<ElementRef<HTMLInputElement>>('scan');
  private readonly reasonBox = viewChild<ElementRef<HTMLInputElement>>('reasonBox');
  private retryTimer: ReturnType<typeof setTimeout> | undefined;
  private followTimer: ReturnType<typeof setTimeout> | undefined;
  /** The latest scan's first result. The queue keeps the order, so everything before it has its result by then too. */
  private lastSent: Promise<ScanOutcome> = Promise.resolve('added');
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
        // releaseFirst: F9 asks, and a FRESH F9 closes or cancels. A held F9, also where its repeats come without the
        // `repeat` flag, never asks and confirms in one go (ScreenAction.releaseFirst).
        { id: 'end', label: 'COUNT_CLOSE', shortcut: COUNT_KEYS.end, enabled: open, releaseFirst: true, run: () => this.end() },
        { id: 'cancelCount', label: 'COUNT_CANCEL', shortcut: COUNT_KEYS.cancelCount, enabled: open, run: () => this.askCancel() },
        { id: 'back', label: 'BILL_BACK', shortcut: this.keys.cancel, enabled: computed(() => !!this.panel() && !this.ending()), run: () => this.back() },
      ] : []),
    ], { destroyRef });

    // Scans this person left behind (a refresh, a lost connection, an expired session): sent first, in their order.
    for (const key of this.outbox.waiting()) this.lastSent = this.queue.push(key);
    void this.refresh();

    // The one thing sent by itself when a sign-in comes back (SessionService): this person's waiting scans.
    effect(() => {
      if (branchScopeFromToken(this.session.accessToken()) === this.person) untracked(() => void this.queue.retry());
    });

    const poll = setInterval(() => { if (!this.document.hidden) void this.refresh(); }, COUNT_POLL_MS);
    const online = () => void this.queue.retry();
    const view = this.document.defaultView;
    view?.addEventListener('online', online);
    destroyRef.onDestroy(() => {
      this.keepText();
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
    // A scan with a Hindi or Gujarati keyboard on still types Latin tag numbers (shared/latin-keys.ts).
    if (typeLatin(event, box)) return;
    if (event.key === 'Enter') {
      event.preventDefault();
      this.sendText();
    } else if (event.key === 'Tab' && !event.shiftKey && !event.ctrlKey && !event.altKey) {
      // Some scanners end with Tab: then it is their Enter, and the cursor stays for the next piece.
      if (this.sendText()) event.preventDefault();
    } else if (event.key === 'Escape' && box.value) {
      this.takeText(); // this Esc was for the text
      event.preventDefault();
      event.stopPropagation();
    } else if (event.key === 'Escape') {
      this.onEscape(event);
    }
  }

  /** The registry leaves Esc alone while the cursor is in a text field, so the two fields here pass it on. */
  onEscape(event: Event) {
    event.preventDefault();
    void this.registry.run('back');
  }

  /** The Add button: Enter for the mouse. */
  addTyped() {
    this.sendText();
    this.focusBox();
  }

  /**
   * Leaving the box sends what is in it. Not when the whole window or tab lost the focus: the person comes back to it.
   * The cursor always comes back to the box, unless it went to something one can type in or press.
   */
  onBlur(event: FocusEvent) {
    if (this.gone || !this.document.hasFocus() || this.document.visibilityState === 'hidden') return;
    this.sendText();
    if (event.relatedTarget || this.panel() === 'cancel') return;
    setTimeout(() => { if (!this.gone && this.document.activeElement === this.document.body) this.focusBox(); });
  }

  onBeforeUnload(event: BeforeUnloadEvent) {
    // preventDefault() makes the browser ask in its own words; a page can't choose them.
    if (this.box()?.nativeElement.value.trim() || this.queue.busy()) event.preventDefault();
  }

  /**
   * The route's canDeactivate. Sends what is in the box and waits for the answers. Without them it asks, because scans
   * kept on this PC are only sent while this page is open.
   */
  async mayLeave(): Promise<boolean> {
    if (!this.session.accessToken()) {
      this.keepText(); // the session has expired: nothing can be sent, and the sign-in page must not be held up
      return true;
    }
    const refusedBefore = this.outbox.refused().length;
    this.sendText();
    await Promise.race([this.lastSent, new Promise((done) => setTimeout(done, COUNT_LEAVE_WAIT_MS))]);
    if (this.outbox.refused().length > refusedBefore) return false; // the count has ended: its codes are listed here
    if (!this.queue.busy()) return true;
    const leave = await this.confirm.ask({ title: 'COUNT_LEAVE_TITLE', message: 'COUNT_LEAVE_WAITING', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
    // The dialog gives the cursor back to the link that was clicked: the next scan would go nowhere.
    if (!leave) this.focusBox();
    return leave;
  }

  /** Empties the box, so whoever comes second (Enter, then the blur) finds nothing: one text is never sent twice. */
  private takeText(): { code: string; typed: boolean } | null {
    const box = this.box()?.nativeElement;
    if (!box) return null;
    const code = box.value;
    box.value = ''; // free for the next piece before anything is sent
    const typed = this.timing.take(code.length);
    return code.trim() ? { code, typed } : null;
  }

  /** From the box to the outbox (storage). */
  private keepText(): { key: string; code: string } | null {
    const count = this.count();
    const text = count && this.takeText();
    return text ? this.outbox.add(count.id, text.code, text.typed) : null;
  }

  /** Every way text leaves the box ends here. Null when there was none. */
  sendText(): { key: string; code: string; outcome: Promise<ScanOutcome> } | null {
    const scan = this.keepText();
    if (!scan) return null;
    this.notice.set(null);
    if (this.panel() === 'close') this.back(); // someone is still scanning
    return { key: scan.key, code: scan.code.trim(), outcome: (this.lastSent = this.queue.push(scan.key)) };
  }

  /** ScanQueue's handler: one scan at a time. */
  private async send(key: string): Promise<ScanResult> {
    const scan = this.outbox.get(key);
    if (!scan) return 'refused';
    if (branchScopeFromToken(this.session.accessToken()) !== this.person) {
      // This tab's sign-in is over, or the browser now belongs to someone else (SessionService "Another user"): the
      // scan waits, and goes by itself once its own person is signed in again (the effect in the constructor).
      if (!this.gone) this.stopText.set(this.text('SESSION_NOT_SIGNED_IN'));
      return 'keep';
    }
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
        // The box may be about to go. Sent to the count it was meant for, its text comes back as "not counted".
        this.sendText();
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

  /**
   * F9: the first press asks, with fresh numbers; the second, fresh one closes. A held key, flagged as a repeat or not,
   * is ignored by the registry (releaseFirst).
   * With text in the box it only sends that, whatever is open: the person has not seen its answer yet.
   */
  private async end(): Promise<void> {
    this.notice.set(null);
    const sent = this.sendText();
    if (sent) {
      this.panelError.set(null);
      // No answer or "count ended": their own banners say so.
      if (await sent.outcome !== 'added' || this.gone) return;
      const good = !!this.last().find((s) => s.key === sent.key)?.good;
      this.notice.set({ good, text: this.text(good ? 'COUNT_ADDED_PRESS_AGAIN' : 'COUNT_CHECK_PRESS_AGAIN', { code: sent.code }) });
      return;
    }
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

  private async askCancel(): Promise<void> {
    this.notice.set(null);
    const sent = this.sendText();
    if (sent && (await sent.outcome !== 'added' || this.gone || !this.count())) return;
    if (this.panel() !== 'cancel') this.reason.set('');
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
