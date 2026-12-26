import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { CfConfirm } from '@cf/ui/templates';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, formatNumber } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { istTime } from '../../../core/data/ist-time';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { OldGoldApi, OldGoldDetail, OldGoldList, OldGoldLot, OldGoldShow } from '../old-gold-api';
import { BOOK_FILTER, BOOK_FILTER_LAYOUT, BOOK_GRID, REASON_FORM, REASON_LAYOUT } from '../old-gold.defs';

type Row = Record<string, unknown>;
export const BOOK_KEYS = { search: 'F9', bill: 'Alt+B', use: 'Alt+U' };

const money = (v: number): string => formatNumber(v, 2);

/**
 * The old gold book (D22) for those who may see the figures (oldGold.view). It opens with what is still open: packets nobody
 * weighed a second time, and missing ones, of any day. Below, what each person took in, so that a pattern shows and not only
 * one packet. Enter shows a packet's weighings and where it was.
 */
@Component({
  selector: 'app-old-gold-book',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './book.html',
  styleUrl: './book.scss',
})
export class OldGoldBook {
  /** `/old-gold/42`: opened from the evening summary, with that packet shown. */
  readonly id = input<string>();

  private readonly api = inject(OldGoldApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly confirm = inject(CfConfirm);
  private readonly canSend = inject(SessionService).can(Permission.oldGoldSend);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = BOOK_KEYS;
  readonly filterEntity = BOOK_FILTER;
  readonly filterLayout = BOOK_FILTER_LAYOUT;
  readonly def = BOOK_GRID;

  readonly reasonEntity = REASON_FORM;
  readonly reasonLayout = REASON_LAYOUT;

  readonly filter = signal<Row>({});
  /** The reason for taking the shown packet out of the safe is being typed (Alt+U). */
  readonly using = signal(false);
  readonly useValue = signal<Row>({});
  readonly busy = signal(false);
  readonly answer = signal<OldGoldList | null>(null);
  readonly rows = computed<readonly Row[]>(() => (this.answer()?.lots ?? []).map((l) => this.row(l)));
  readonly people = computed(() => (this.answer()?.people ?? []).map((p) => ({
    name: p.name ?? '?', packets: p.packets, amount: money(p.amount), open: p.open, diff: money(p.diffAmount), short: p.diffAmount < 0,
  })));
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly detail = signal<OldGoldDetail | null>(null);
  readonly shown = computed(() => {
    const d = this.detail();
    if (!d) return null;
    const wt = (v: number | null) => (v == null ? '–' : formatNumber(v, 3));
    return {
      no: d.lot.lotNo, description: d.lot.fromBatchId ? this.text('OLD_GOLD_BAR') : d.lot.description, bar: !!d.lot.fromBatchId, useReason: d.lot.useReason,
      batch: d.lot.fromBatchId ?? d.lot.sentBatchId,
      rows: [
        { who: this.text(d.lot.fromBatchId ? 'OLD_GOLD_RECORDED' : 'OLD_GOLD_ON_BILL'), by: d.lot.takenBy ?? '?', at: '', gross: wt(d.lot.grossWt), net: wt(d.lot.netWt), touch: wt(d.lot.touchPercent),
          fine: wt(d.lot.fineWt), diff: '', note: '' },
        ...d.checks.map((c) => ({
          who: this.text(c.found ? 'OLD_GOLD_CHECK_NO' : 'OLD_GOLD_CHECK_NOT_FOUND', { no: c.checkNo }), by: c.checkedBy, at: istTime(c.checkedAt),
          gross: wt(c.grossWt), net: wt(c.netWt), touch: wt(c.touchPercent), fine: wt(c.fineWt), diff: money(c.diffAmount),
          note: c.reason ?? (c.needsReason ? this.text('OLD_GOLD_NO_REASON') : ''),
        })),
      ],
      moves: d.moves.map((m) => `${istTime(m.movedAt)} · ${this.text(`OLD_GOLD_PLACE_${m.toPlace}`)} · ${m.movedBy ?? '?'}`),
    };
  });

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), this.using() ? ['search', 'closeDetail'] : ['search', 'bill', 'use', 'closeDetail']));
  readonly status = computed(() => [this.messages.resolve('CF_RECORD_COUNT', { count: this.rows().length }).text]);
  private readonly form = viewChild<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');
  private readonly useForm = viewChild<CfForm>('use');
  private request = 0;
  private detailRequest = 0;

  constructor() {
    const destroyRef = inject(DestroyRef);
    const open = computed(() => !!this.detail());
    const [originLabel, using] = [this.originLabel, this.using];
    this.registry.register([
      {
        // One F9: it searches, or saves the reason while one is being typed. The getter keeps the status bar's text in step.
        id: 'search', get label() { return using() ? 'OLD_GOLD_USE' : 'CASH_SEARCH'; }, shortcut: this.keys.search,
        enabled: computed(() => (using() ? !this.busy() : !this.loading())), run: () => (using() ? this.saveUse() : this.search()),
      },
      {
        id: 'use', label: 'OLD_GOLD_USE', shortcut: this.keys.use,
        enabled: computed(() => this.canSend && !this.using() && this.detail()?.lot.place === 'SAFE'), run: () => this.startUse(),
      },
      { id: 'bill', get label() { return originLabel(); }, shortcut: this.keys.bill, enabled: open, run: () => this.openOrigin() },
      { id: 'closeDetail', label: 'OLD_GOLD_CLOSE_DETAIL', shortcut: this.cfKeys.cancel, enabled: open, run: () => this.closeDetail() },
    ], { destroyRef });
    destroyRef.onDestroy(() => { this.request++; this.detailRequest++; });
    effect(() => {
      const id = Number(this.id());
      untracked(() => { if (id) void this.open({ id }); });
    });
    void this.load(true);
  }

  async search(): Promise<void> {
    const form = this.form();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    this.detail.set(null);
    await this.load(false);
  }

  async open(row: Row): Promise<void> {
    const mine = ++this.detailRequest;
    try {
      const detail = await this.api.get(Number(row['id']));
      if (mine !== this.detailRequest) return;
      this.using.set(false);
      this.detail.set(detail);
    } catch (error) {
      if (mine === this.detailRequest) this.fail(error);
    }
  }

  readonly canUse = computed(() => this.canSend && this.detail()?.lot.place === 'SAFE' && !this.using());
  /** A packet leads to its bill, a bar to the batch it was melted from. */
  readonly originLabel = computed(() => (this.detail()?.lot.fromBatchId ? 'OLD_GOLD_OPEN_BATCH' : 'OLD_GOLD_OPEN_BILL'));

  private startUse(): void {
    this.useValue.set({});
    this.using.set(true);
    afterNextRender(() => this.useForm()?.focusFirst(), { injector: this.injector });
  }

  private async saveUse(): Promise<void> {
    const form = this.useForm()!;
    if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
    if (!(await this.confirm.ask({ title: 'OLD_GOLD_USE_TITLE', message: 'OLD_GOLD_USE_MESSAGE', confirm: 'OLD_GOLD_USE', cancel: 'BILL_BACK' }))) return;
    this.busy.set(true);
    try {
      this.detail.set(await this.api.use(this.detail()!.lot.id, String(this.useValue()['reason']).trim()));
      this.using.set(false);
      await this.load(false);
    } catch (error) {
      this.fail(error); // the form stays: the same reason sent again is safe
    } finally {
      this.busy.set(false);
    }
  }

  private closeDetail(): void {
    if (this.using()) return this.using.set(false);
    const id = this.detail()!.lot.id;
    this.detail.set(null);
    afterNextRender(() => { if (!this.grid()?.focusCell(id, 'lotNo')) this.grid()?.focusFirst(); }, { injector: this.injector });
  }

  private openOrigin(): void {
    const { fromBatchId, invoiceId } = this.detail()!.lot;
    void this.router.navigate(fromBatchId ? ['/old-gold/batches', fromBatchId] : ['/sales/bill', invoiceId]);
  }

  openBatch(id: number): void {
    void this.router.navigate(['/old-gold/batches', id]);
  }

  private async load(first: boolean): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const f = this.filter();
      const answer = await this.api.list({ show: (f['show'] as OldGoldShow) ?? 'OPEN', from: (f['from'] as string) || null, to: (f['to'] as string) || null });
      if (mine !== this.request) return;
      this.answer.set(answer);
      this.error.set(null);
      if (first) afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      if (mine === this.request) this.fail(error);
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  private row(l: OldGoldLot): Row {
    return {
      ...l, placeText: this.text(`OLD_GOLD_PLACE_${l.place}`), metal: this.text(`METAL_${l.metalType}`),
      marks: [
        l.reasonMissing ? this.text('OLD_GOLD_NO_REASON') : '',
        l.samePerson ? this.text('OLD_GOLD_SAME_PERSON') : '',
        l.firstDiffAmount != null ? this.text('OLD_GOLD_FIRST_DIFF', { times: l.checks, first: `${l.firstDiffAmount < 0 ? '-' : ''}₹${money(Math.abs(l.firstDiffAmount))}` }) : '',
      ].filter(Boolean).join(' · '),
    };
  }

  private fail(error: unknown): void {
    const failure = failureOf(error);
    this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('CASH_NO_ANSWER')));
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
