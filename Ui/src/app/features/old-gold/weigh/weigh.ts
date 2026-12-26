import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, signal, viewChild } from '@angular/core';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, Decimal, FieldMessage, formatNumber } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { OldGoldApi, OldGoldCheckRequest, OldGoldCheckResult, OldGoldWaiting } from '../old-gold-api';
import { REASON_FORM, REASON_LAYOUT, WAITING_GRID, WEIGH_FORM, WEIGH_LAYOUT } from '../old-gold.defs';

type Row = Record<string, unknown>;

/** F9 asks and F9 again saves, as on the bill. Alt+X: there is no such packet. Alt+R sends again after a lost answer. */
export const WEIGH_KEYS = { save: 'F9', notFound: 'Alt+X', retry: 'Alt+R' };

const signed = (value: number, scale: number): string => (value > 0 ? '+' : '') + formatNumber(value, scale);
/** -₹22,283.10 */
const rupees = (value: number): string => `${value < 0 ? '-' : value > 0 ? '+' : ''}₹${formatNumber(Math.abs(value), 2)}`;

/**
 * The second weighing of old gold (D22), BLIND: the screen has no figure of the bill until the weighing is stored, because the
 * server sends none. Then it shows both side by side with the difference, and asks for a reason when the difference is large.
 *
 * One packet after the other: list → weigh → result → list. A stored weighing never changes; a mistake is weighed again by a
 * manager, and the owner sees both.
 */
@Component({
  selector: 'app-old-gold-weigh',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './weigh.html',
  styleUrl: './weigh.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)' },
})
export class OldGoldWeigh {
  private readonly api = inject(OldGoldApi);
  private readonly messages = inject(MessageService);
  private readonly session = inject(SessionService);
  private readonly confirm = inject(CfConfirm);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = WEIGH_KEYS;

  readonly def = WAITING_GRID;
  readonly weighEntity = WEIGH_FORM;
  readonly weighLayout = WEIGH_LAYOUT;
  readonly reasonEntity = REASON_FORM;
  readonly reasonLayout = REASON_LAYOUT;

  readonly waiting = signal<readonly OldGoldWaiting[]>([]);
  readonly rows = computed<readonly Row[]>(() => this.waiting().map((w) => ({
    ...w, metal: this.text(`METAL_${w.metalType}`),
    state: [w.missing ? this.text('OLD_GOLD_PLACE_MISSING') : '', this.blocked(w) ? this.text('OLD_GOLD_YOURS') : ''].filter(Boolean).join(' · '),
  })));
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);

  readonly packet = signal<OldGoldWaiting | null>(null);
  readonly value = signal<Row>({});
  readonly formMessages = signal<readonly FieldMessage[]>([]);
  /** Asked before saving, because a weighing can't be changed: what will be stored, in words. */
  readonly prompt = signal<{ found: boolean; title: string; line: string } | null>(null);
  /** The answer: the only source of the bill's figures on this screen. */
  readonly result = signal<OldGoldCheckResult | null>(null);
  readonly reasonValue = signal<Row>({});
  /** Sent, and nobody knows whether it was saved: the same body goes again with Alt+R. */
  readonly lost = signal<OldGoldCheckRequest | null>(null);

  readonly phase = computed<'list' | 'weigh' | 'result'>(() => (this.result() ? 'result' : this.packet() ? 'weigh' : 'list'));
  readonly reasonOpen = computed(() => { const c = this.result()?.check; return !!c && c.needsReason && !c.reason; });

  /** Bill and weighing side by side. */
  readonly compared = computed(() => {
    const r = this.result();
    if (!r) return null;
    const { lot, check } = r;
    const wt = (v: number | null) => (v == null ? '–' : formatNumber(v, 3));
    return {
      no: lot.lotNo, place: this.text(`OLD_GOLD_PLACE_${lot.place}`), found: check.found,
      rows: [
        { label: 'OLD_GOLD_GROSS', bill: wt(lot.grossWt), weighed: wt(check.grossWt), diff: signed(check.grossDiffWt, 3) },
        { label: 'BILL_NET_WT', bill: wt(lot.netWt), weighed: wt(check.netWt), diff: null },
        { label: 'BILL_TOUCH', bill: wt(lot.touchPercent), weighed: wt(check.touchPercent), diff: null },
        { label: 'OLD_GOLD_FINE', bill: wt(lot.fineWt), weighed: wt(check.fineWt), diff: signed(check.fineDiffWt, 3) },
      ],
      amount: rupees(check.diffAmount), short: check.diffAmount < 0, limit: formatNumber(check.limitAmount, 2), reason: check.reason,
    };
  });

  readonly statusKeys = computed(() => keyHints(this.registry.actions(),
    this.prompt() ? ['confirmWeigh', 'cancelWeigh'] : ['retry', 'save', 'notFound', 'back']));

  private checkKey = newUuid();
  private closePrompt: (() => void) | null = null;
  private request = 0;
  private readonly grid = viewChild<CfGrid>('grid');
  private readonly form = viewChild<CfForm>('form');
  private readonly reasonForm = viewChild<CfForm>('reason');
  private readonly promptPanel = viewChild<ElementRef<HTMLElement>>('promptPanel');

  constructor() {
    const destroyRef = inject(DestroyRef);
    const free = computed(() => !this.busy() && !this.lost() && !this.prompt());
    const phase = this.phase;
    const label = computed(() => (phase() === 'weigh' ? 'OLD_GOLD_SAVE' : this.reasonOpen() ? 'OLD_GOLD_SAVE_REASON' : 'OLD_GOLD_NEXT'));
    this.registry.register([
      {
        // A getter: what F9 does here depends on where the screen is.
        id: 'save', get label() { return label(); }, shortcut: this.keys.save, enabled: computed(() => free() && phase() !== 'list'),
        run: () => (phase() === 'weigh' ? this.ask(true) : this.reasonOpen() ? this.saveReason() : this.next()),
      },
      { id: 'notFound', label: 'OLD_GOLD_NOT_FOUND', shortcut: this.keys.notFound, enabled: computed(() => free() && phase() === 'weigh'), run: () => this.ask(false) },
      { id: 'back', label: 'BILL_BACK', shortcut: this.cfKeys.cancel, enabled: computed(() => free() && phase() === 'weigh'), run: () => this.back() },
      { id: 'retry', label: 'BILL_RETRY', shortcut: this.keys.retry, enabled: computed(() => !this.busy() && !!this.lost()), run: () => this.send(this.lost()!) },
    ], { destroyRef });
    destroyRef.onDestroy(() => {
      this.request++;
      this.closePrompt?.();
    });
    void this.load();
  }

  /** The one who took a packet never weighs it; only an owner may, and it is marked. The server decides. */
  private blocked(w: OldGoldWaiting): boolean {
    return w.mine && this.session.session()?.role !== 'OWNER';
  }

  pick(row: Row): void {
    const packet = this.waiting().find((w) => w.id === row['id']);
    if (!packet || this.busy()) return;
    if (this.blocked(packet)) return this.error.set(this.text('OLD_GOLD_YOURS_LONG', { no: packet.lotNo }));
    this.error.set(null);
    this.value.set({});
    this.formMessages.set([]);
    this.checkKey = newUuid();
    this.packet.set(packet);
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private async back(): Promise<void> {
    if (this.typed() && !(await this.confirm.discardChanges())) return;
    this.next();
  }

  /** To the list, read again: somebody else may have weighed a packet meanwhile. */
  private next(): void {
    this.packet.set(null);
    this.result.set(null);
    this.reasonValue.set({});
    void this.load();
  }

  private typed(): boolean {
    return this.phase() === 'weigh' && ['grossWt', 'lessWt', 'touchPercent'].some((f) => this.value()[f] != null && this.value()[f] !== '');
  }

  /** First F9 or Alt+X: what will be stored. Nothing is saved yet. */
  private async ask(found: boolean): Promise<void> {
    this.error.set(null);
    this.formMessages.set([]);
    const packet = this.packet()!;
    if (found) {
      const form = this.form()!;
      if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
      const gross = Decimal.from(this.value()['grossWt'])!;
      const less = Decimal.from(this.value()['lessWt']) ?? Decimal.ZERO;
      if (gross.compare(less) <= 0) {
        this.formMessages.set([{ code: 'OLD_GOLD_LESS_TOO_MUCH', text: this.text('OLD_GOLD_LESS_TOO_MUCH'), field: 'lessWt', displayType: 'INLINE' }]);
        return void form.focusField('lessWt');
      }
    }
    this.prompt.set({
      found,
      title: this.text(found ? 'OLD_GOLD_ASK' : 'OLD_GOLD_ASK_NOT_FOUND', { no: packet.lotNo }),
      line: found
        ? this.text('OLD_GOLD_ASK_LINE', {
            gross: formatNumber(this.value()['grossWt'], 3), less: formatNumber(this.value()['lessWt'] ?? 0, 3), touch: formatNumber(this.value()['touchPercent'], 3),
          })
        : this.text('OLD_GOLD_ASK_NOT_FOUND_LINE'),
    });
    // A modal scope, as on the bill: only a fresh F9 saves and only Esc goes back. Enter (a scanner) does nothing.
    const unregister = this.registry.register([
      { id: 'confirmWeigh', label: 'OLD_GOLD_SAVE', enabled: signal(true), shortcut: this.keys.save, releaseFirst: true, run: () => { void this.save(); } },
      { id: 'cancelWeigh', label: 'BILL_BACK', enabled: signal(true), shortcut: this.cfKeys.cancel, run: () => this.cancel() },
    ], { modal: true });
    this.closePrompt = () => {
      unregister();
      this.closePrompt = null;
      this.prompt.set(null);
    };
    afterNextRender(() => this.promptPanel()?.nativeElement.focus(), { injector: this.injector });
  }

  private cancel(): void {
    this.closePrompt?.();
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private async save(): Promise<void> {
    if (!this.closePrompt) return;
    const { found } = this.prompt()!;
    this.closePrompt();
    const v = this.value();
    const exact = (name: string) => (found ? Decimal.from(v[name])?.toString(3) ?? null : null);
    await this.send({
      checkKey: this.checkKey, lotId: this.packet()!.id, found, grossWt: exact('grossWt'), lessWt: exact('lessWt'), touchPercent: exact('touchPercent'),
    });
  }

  private async send(body: OldGoldCheckRequest): Promise<void> {
    const doubt = !!this.lost();
    await this.write(async () => {
      this.result.set(await this.api.check(body));
      this.lost.set(null);
      if (this.reasonOpen()) afterNextRender(() => this.reasonForm()?.focusFirst(), { injector: this.injector });
    }, (status, unknown) => {
      // Signed out or throttled says nothing about an earlier try: still not known.
      if (unknown || (doubt && [401, 429].includes(status))) return this.lost.set(body);
      this.lost.set(null);
      // Somebody else was first, or the bill was cancelled: the list as it is now, with the reason above it.
      if (status === 409 || status === 403) this.next();
    });
  }

  private async saveReason(): Promise<void> {
    const form = this.reasonForm()!;
    if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
    const r = this.result()!;
    await this.write(async () => {
      const check = await this.api.reason(r.check.id, String(this.reasonValue()['reason']).trim());
      this.result.set({ ...r, check });
    }, () => undefined); // the form stays: F9 sends the same reason again, which is safe
  }

  private async write(call: () => Promise<void>, failed: (status: number, unknown: boolean) => void): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    this.formMessages.set([]);
    try {
      await call();
    } catch (error) {
      const failure = failureOf(error);
      const inline = failure.unknown ? [] : failure.messages.filter((m) => m.field && WEIGH_FORM.fields.some((f) => f.name === m.field));
      this.formMessages.set(inline.map((m) => ({ code: m.code, text: m.text, field: m.field!, displayType: 'INLINE' })));
      const rest = failure.messages.filter((m) => !inline.includes(m)).map((m) => m.text).join(' ');
      if (rest || !inline.length) this.error.set(serverErrorText(failure) ?? (rest || this.text('CASH_NO_ANSWER')));
      failed(failure.status, failure.unknown);
    } finally {
      this.busy.set(false);
    }
  }

  private async load(): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const waiting = await this.api.waiting();
      if (mine !== this.request) return;
      this.waiting.set(waiting);
      afterNextRender(() => { if (this.phase() === 'list') this.grid()?.focusFirst(); }, { injector: this.injector });
    } catch (error) {
      if (mine !== this.request) return;
      const failure = failureOf(error);
      this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('CASH_NO_ANSWER')));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  hasUnsavedChanges(): boolean {
    return this.busy() || !!this.lost() || this.typed();
  }

  async mayLeave(): Promise<boolean> {
    if (!this.hasUnsavedChanges()) return true;
    if (!this.busy() && !this.lost()) return this.confirm.discardChanges();
    return this.confirm.ask({ title: 'OLD_GOLD_LEAVE_TITLE', message: 'OLD_GOLD_LEAVE_UNKNOWN', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
  }

  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedChanges()) event.preventDefault();
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
