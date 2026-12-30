import { afterNextRender, Component, computed, DestroyRef, inject, Injector, signal, viewChild } from '@angular/core';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { Decimal, FieldMessage, formatNumber } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { istTime } from '../../../core/data/ist-time';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { OldGoldApi, OldGoldWaiting } from '../../old-gold/old-gold-api';
import { CashApi, CashCloseResult, CashCountRequest, CashCountResult, CashDayState, supplierCashText } from '../cash-api';
import { CASH_CLOSE, CASH_CLOSE_LAYOUT, CASH_CLOSE_REASON_ONLY, CASH_COUNT, CASH_COUNT_LAYOUT, NOTES } from '../cash.defs';

type Row = Record<string, unknown>;

/** Keys of this screen only. F9 sends (the count, then the closing), as on the stock count; Alt+N counts again. */
export const CLOSE_KEYS = { send: 'F9', again: 'Alt+N', otherDay: 'Alt+Y', retry: 'Alt+R' };

const money = (value: number | null | undefined): string => (value == null ? '' : formatNumber(value, 2));
const signed = (value: number): string => (value > 0 ? `+${money(value)}` : money(value));
const newKey = (): string => crypto.randomUUID();

/**
 * Closing the day (D21). The count is BLIND: the screen has no expected amount, and asks for none, until the server answers
 * the count. Then it shows how the expected amount is made up, the difference, the slips, and the closing.
 * <ul>
 * <li>A lost answer: the same key is sent again (Alt+R), so a count or a closing is never stored twice.</li>
 * <li>Counting again (Alt+N) is a new count; the first one stays, and the owner sees both.</li>
 * <li>Before closing, the day is read again: bills or entries that came after the count are named once, and F9 again
 * closes anyway (they go to the next closing).</li>
 * </ul>
 */
/** Bills, refunds, entries, receipts, payments to suppliers and money back from them since a count: none. */
const NOTHING_SINCE = '0/0/0/0/0/0';

@Component({
  selector: 'app-cash-close',
  imports: [CfBanner, CfForm, CfStatusBar, MsgPipe],
  templateUrl: './cash-close.html',
  styleUrl: './cash-close.scss',
})
export class CashClose {
  private readonly api = inject(CashApi);
  private readonly oldGoldApi = inject(OldGoldApi);
  private readonly messages = inject(MessageService);
  private readonly injector = inject(Injector);
  private readonly session = inject(SessionService);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = CLOSE_KEYS;
  readonly canTakeOut = this.session.can(Permission.cashTakeOut);
  readonly branch = this.session.session()?.branchName ?? '';

  readonly countEntity = CASH_COUNT;
  readonly countLayout = CASH_COUNT_LAYOUT;
  readonly closeEntity = CASH_CLOSE;
  readonly closeLayout = this.canTakeOut ? CASH_CLOSE_LAYOUT : CASH_CLOSE_REASON_ONLY;

  readonly state = signal<CashDayState | null>(null);
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  /** The day asked for; null = today (the server's day, not this PC's). */
  private readonly asked = signal<string | null>(null);

  readonly countValue = signal<Row>({});
  readonly countMessages = signal<readonly FieldMessage[]>([]);
  /** The answer to the count: the only source of an expected amount on this screen. */
  readonly result = signal<CashCountResult | null>(null);
  readonly closeValue = signal<Row>({});
  readonly closeMessages = signal<readonly FieldMessage[]>([]);
  readonly closed = signal<CashCloseResult | null>(null);
  /** Bills and entries after the count that the person was already told about (F9 again closes). */
  private readonly toldSince = signal<string | null>(null);
  readonly sinceText = signal<string | null>(null);
  /** The request whose answer was lost, sent again with the same key by Alt+R. */
  private lost: (() => Promise<void>) | null = null;
  readonly lostAnswer = signal(false);

  private countKey = newKey();
  private closeKey = newKey();
  private readonly countForm = viewChild<CfForm>('count');
  private readonly closeForm = viewChild<CfForm>('close');
  private request = 0;

  readonly phase = computed<'loading' | 'closed' | 'count' | 'result'>(() => {
    const s = this.state();
    if (!s) return 'loading';
    if (this.closed() || s.closed) return 'closed';
    return this.result() ? 'result' : 'count';
  });

  /** Old gold nobody weighed a second time yet (D22): said here, because the day ends here. It never stops the closing. */
  private readonly oldGold = signal<readonly OldGoldWaiting[]>([]);
  readonly oldGoldText = computed(() => {
    const open = this.oldGold();
    if (!open.length) return null;
    const names = open.slice(0, 5).map((w) => w.lotNo).join(', ') + (open.length > 5 ? ', …' : '');
    return this.text('CASH_OLD_GOLD_WAITING', { count: open.length, list: names });
  });

  readonly dayText = computed(() => {
    const s = this.state();
    if (!s) return '';
    const day = formatDateOnly(s.day);
    return s.fromDay === s.day ? day : `${formatDateOnly(s.fromDay)} – ${day}`;
  });
  readonly isToday = computed(() => this.state()?.day === this.state()?.today);
  readonly severalDays = computed(() => { const s = this.state(); return !!s && s.fromDay !== s.day; });
  readonly otherDay = computed(() => {
    const s = this.state();
    return s?.closableDays.find((d) => d !== s.day) ?? null;
  });

  /** The parts of the expected amount, en-IN, from the server's answer only. */
  readonly breakdown = computed(() => {
    const r = this.result();
    if (!r) return null;
    const k = r.count;
    return {
      no: k.countNo, by: k.createdBy, at: istTime(k.createdAt),
      opening: money(k.opening), openingFrom: k.prevDay ? formatDateOnly(k.prevDay) : null,
      late: k.prevDay && k.late !== 0 ? signed(k.late) : null,
      billsCash: money(k.billsCash), refundsCash: money(k.refundsCash), otherIn: money(k.otherIn), otherOut: money(k.otherOut),
      receiptsIn: k.receiptsIn ? money(k.receiptsIn) : null, receiptsOut: k.receiptsOut ? money(k.receiptsOut) : null,
      suppliersOut: k.suppliersOut ? money(k.suppliersOut) : null, suppliersIn: k.suppliersIn ? money(k.suppliersIn) : null,
      expected: money(k.expected), counted: money(k.counted), difference: signed(k.difference), short: k.difference < 0, over: k.difference > 0,
      limit: money(r.limit), reasonNeeded: r.reasonNeeded,
      first: r.firstDifference == null ? null : signed(r.firstDifference),
      slips: [
        { label: 'CASH_CARD', total: money(k.cardTotal), slip: money(k.cardSlip), diff: k.cardSlip == null ? null : signed(Decimal.from(k.cardSlip)!.minus(Decimal.from(k.cardTotal)!).toNumber()) },
        { label: 'CASH_UPI', total: money(k.upiTotal), slip: money(k.upiSlip), diff: k.upiSlip == null ? null : signed(Decimal.from(k.upiSlip)!.minus(Decimal.from(k.upiTotal)!).toNumber()) },
        { label: 'CASH_BANK', total: money(k.bankTotal), slip: '', diff: null },
        { label: 'CASH_CHEQUE', total: money(k.chequeTotal), slip: '', diff: null },
      ],
      after: [...r.entriesAfterFirstCount.map((e) => ({
        id: String(e.id), at: e.createdAt, text: `${this.text(`CASH_KIND_${e.kind}`)} ${e.direction === 'IN' ? '+' : '−'}${money(e.amount)} · ${e.note ?? ''}`,
        who: `${e.createdBy} · ${istTime(e.createdAt)}`,
      })), ...r.suppliersAfterFirstCount.map((p, i) => ({ // the server names no supplier and no voucher here (D27)
        id: `s${i}`, at: p.createdAt, text: `${this.text(supplierCashText(p))} ${p.amount < 0 ? '−' : '+'}${money(Math.abs(p.amount))}`,
        who: `${p.createdBy} · ${istTime(p.createdAt)}`,
      }))].sort((a, b) => a.at.localeCompare(b.at)),
    };
  });

  /** What stays in the drawer for tomorrow: counted − taken out, exact. */
  readonly staysText = computed(() => {
    const r = this.result();
    if (!r) return '';
    const v = this.closeValue();
    const out = [v['toBank'], v['byOwner']].reduce<Decimal>((sum, x) => sum.plus(Decimal.from(x) ?? Decimal.ZERO), Decimal.ZERO);
    return money(Decimal.from(r.count.counted)!.minus(out).toNumber());
  });

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['send', 'again', 'otherDay', 'retry']));

  constructor() {
    const destroyRef = inject(DestroyRef);
    const phase = this.phase;
    this.registry.register([
      {
        id: 'send', label: 'CASH_SEND', shortcut: this.keys.send,
        enabled: computed(() => !this.busy() && (phase() === 'count' || phase() === 'result')),
        run: () => (phase() === 'count' ? this.sendCount() : this.close()),
      },
      { id: 'again', label: 'CASH_COUNT_AGAIN', shortcut: this.keys.again, enabled: computed(() => !this.busy() && phase() === 'result'), run: () => this.countAgain() },
      {
        id: 'otherDay', label: 'CASH_OTHER_DAY', shortcut: this.keys.otherDay,
        enabled: computed(() => !this.busy() && !!this.otherDay() && phase() !== 'result'), run: () => this.switchDay(),
      },
      { id: 'retry', label: 'CASH_RETRY', shortcut: this.keys.retry, enabled: computed(() => !this.busy()), run: () => this.retry() },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    void this.load();
    // Not awaited and never an error here: the closing must work without it, and the evening summary says it again.
    if (this.session.can(Permission.oldGoldCheck)) void this.oldGoldApi.waiting().then((w) => this.oldGold.set(w), () => undefined);
  }

  /** The count: notes, coins and slips, and nothing else (D21). The answer brings the expected amount. */
  async sendCount(): Promise<void> {
    const form = this.countForm();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    const s = this.state()!;
    const v = this.countValue();
    const whole = (name: string) => Number((Decimal.from(v[name]) ?? Decimal.ZERO).toString(0));
    const amount = (name: string, blank: '0' | null) => (Decimal.from(v[name])?.toString(2) ?? blank) as string;
    const body: CashCountRequest = {
      countKey: this.countKey, day: s.day,
      notes500: whole('notes500'), notes200: whole('notes200'), notes100: whole('notes100'),
      notes50: whole('notes50'), notes20: whole('notes20'), notes10: whole('notes10'),
      coins: amount('coins', '0'), cardSlip: amount('cardSlip', null), upiSlip: amount('upiSlip', null),
    };
    await this.send(async () => {
      const result = await this.api.count(body);
      this.countKey = newKey(); // the next count is another count
      this.result.set(result);
      this.toldSince.set(null);
      this.sinceText.set(null);
      this.closeValue.set({});
      afterNextRender(() => this.closeForm()?.focusFirst(), { injector: this.injector });
    }, (messages) => this.countMessages.set(messages));
  }

  /** Closes with the count shown. Bills or entries after it are named once; F9 again closes anyway. */
  async close(): Promise<void> {
    const form = this.closeForm();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    const result = this.result()!;
    // Read the day again: what came after this count (point 5). Never a refusal.
    try {
      const fresh = await this.api.day(this.state()!.day);
      const since = fresh.latestCount?.count.id === result.count.id ? fresh.latestCount.sinceCount : null;
      if (fresh.latestCount && fresh.latestCount.count.id !== result.count.id) {
        // Somebody counted again meanwhile: theirs is the latest one, and only that one can close the day.
        this.state.set(fresh);
        this.result.set(fresh.latestCount);
        this.error.set(this.text('CASH_COUNTED_BY_OTHER', { by: fresh.latestCount.count.createdBy }));
        return;
      }
      const signature = since ? `${since.bills}/${since.refunds}/${since.entries}/${since.receipts}/${since.suppliers}/${since.moneyBack}` : NOTHING_SINCE;
      if (signature !== NOTHING_SINCE && this.toldSince() !== signature) {
        this.toldSince.set(signature);
        this.sinceText.set([
          this.text('CASH_SINCE_COUNT', { bills: since!.bills, refunds: since!.refunds, entries: since!.entries }),
          ...(since!.receipts ? [this.text('CASH_SINCE_COUNT_RECEIPTS', { receipts: since!.receipts })] : []),
          ...(since!.suppliers ? [this.text('CASH_SINCE_COUNT_SUPPLIERS', { suppliers: since!.suppliers })] : []),
          ...(since!.moneyBack ? [this.text('CASH_SINCE_COUNT_MONEY_BACK', { count: since!.moneyBack })] : []),
        ].join(' '));
        return;
      }
    } catch {
      // The day could not be read: the closing itself still says whatever is wrong.
    }
    const v = this.closeValue();
    const reason = typeof v['reason'] === 'string' && v['reason'].trim() ? v['reason'].trim() : null;
    const body = {
      closeKey: this.closeKey, countId: result.count.id, reason,
      toBank: Decimal.from(v['toBank'])?.toString(2) ?? null, byOwner: Decimal.from(v['byOwner'])?.toString(2) ?? null,
    };
    await this.send(async () => {
      const done = await this.api.close(body);
      this.closeKey = newKey();
      this.closed.set(done);
    }, (messages) => this.closeMessages.set(messages));
  }

  private countAgain() {
    this.result.set(null);
    this.countValue.set({});
    this.countMessages.set([]);
    this.sinceText.set(null);
    this.error.set(null);
    afterNextRender(() => this.countForm()?.focusFirst(), { injector: this.injector });
  }

  private switchDay() {
    const day = this.otherDay();
    if (!day) return;
    this.asked.set(day);
    this.countAgain();
    void this.load();
  }

  private retry() {
    if (this.lost) {
      const again = this.lost;
      void this.send(again, () => undefined);
    } else void this.load();
  }

  /**
   * One write. A refusal is shown at its field or as a banner; no answer keeps the same key and offers Alt+R, so the write
   * is never done twice.
   */
  private async send(write: () => Promise<void>, inline: (messages: readonly FieldMessage[]) => void): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    inline([]);
    try {
      await write();
      this.lost = null;
      this.lostAnswer.set(false);
    } catch (error) {
      const failure = failureOf(error);
      if (failure.unknown) {
        this.lost = write;
        this.lostAnswer.set(true);
        this.error.set(serverErrorText(failure) ?? this.text('CASH_NO_ANSWER'));
        return;
      }
      this.lost = null;
      this.lostAnswer.set(false);
      const atField = failure.messages.filter((m) => m.displayType === 'INLINE' && m.field);
      inline(atField);
      const rest = failure.messages.filter((m) => !atField.includes(m));
      if (rest.length) this.error.set(rest.map((m) => m.text).join(' '));
      // Closed by someone else, or counted again: show the day as it is now.
      if (failure.status === 409) void this.load(false);
    } finally {
      this.busy.set(false);
    }
  }

  private async load(focus = true): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const state = await this.api.day(this.asked());
      if (mine !== this.request) return;
      this.state.set(state);
      // Somebody (perhaps this person, before a refresh) counted already: they saw the expected amount then.
      if (state.latestCount && !this.result()) this.result.set(state.latestCount);
      if (focus) {
        afterNextRender(() => (this.result() ? this.closeForm()?.focusFirst() : this.countForm()?.focusFirst()), { injector: this.injector });
      }
    } catch (error) {
      if (mine === this.request) this.error.set(this.failureText(error));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  readonly notes = NOTES;

  closedText(): string {
    const done = this.closed();
    const s = this.state();
    if (done) return this.text('CASH_CLOSED_NOW', { by: done.closing.createdBy, at: istTime(done.closing.createdAt), stays: money(done.closing.carriedForward) });
    if (s?.closed) return this.text('CASH_CLOSED_BY', { day: formatDateOnly(s.closed.day), by: s.closed.by, at: istTime(s.closed.at) });
    return '';
  }

  text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.unknown || !failure.messages.length
      ? this.text('CASH_NO_ANSWER') : failure.messages.map((m) => m.text).join(' '));
  }
}
