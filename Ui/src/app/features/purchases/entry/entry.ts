import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, CfScreenParts, Decimal, FieldMessage, formatNumber } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { newUuid } from '../../../core/data/uuid';
import { OneWrite } from '../../../core/data/one-write';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { PurchaseApi, PurchaseSaveRequest, PurchaseSetup } from '../purchase-api';
import { amountOf, chargedFine, gstOf } from '../purchase-math';
import { PURCHASE_HEADER, PURCHASE_HEADER_LAYOUT, PURCHASE_LINES, PURCHASE_TOTALS, PURCHASE_TOTALS_LAYOUT } from '../purchase.defs';

type Row = Record<string, unknown>;
type Part = 'header' | 'lines' | 'totals';
export const ENTRY_KEYS = { save: 'F9', retry: 'Alt+R' };

const LINE_INPUT = ['categoryId', 'purityId', 'pieces', 'grossWt', 'stoneWt', 'chargedPercent', 'ratePerGram', 'extraAmount', 'amount'] as const;

/**
 * A supplier's bill, typed as it stands on the paper (D27). The lines must add up to the paper's total: that one comparison finds most
 * typing mistakes, so there is no second question before saving. A stored bill never changes; it can be cancelled until a piece is tagged.
 */
@Component({
  selector: 'app-purchase-entry',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './entry.html',
  styleUrl: './entry.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)' },
})
export class PurchaseEntry {
  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly confirm = inject(CfConfirm);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = ENTRY_KEYS;
  readonly headerEntity = PURCHASE_HEADER;
  readonly headerLayout = PURCHASE_HEADER_LAYOUT;
  readonly linesDef = PURCHASE_LINES;
  readonly totalsEntity = PURCHASE_TOTALS;
  readonly totalsLayout = PURCHASE_TOTALS_LAYOUT;

  readonly header = viewChild.required<CfForm>('header');
  readonly lines = viewChild.required<CfGrid>('lines');
  readonly totals = viewChild.required<CfForm>('totals');
  readonly parts = new CfScreenParts({ header: this.header, lines: this.lines, totals: this.totals });

  readonly headerValue = signal<Row>({});
  readonly totalsValue = signal<Row>({});
  readonly setup = signal<PurchaseSetup | null>(null);
  readonly ready = signal(false);
  readonly current = signal<Part | null>(null);
  readonly write = new OneWrite<PurchaseSaveRequest>((field) => /^(header|lines|totals)\./.test(field), () => this.text('CASH_NO_ANSWER'));

  // The server's messages, each to its part: `header.supplierBillNo`, `lines.add[1].amount`, `totals.gstAmount`.
  private readonly routed = computed(() => this.parts.routeMessages(this.write.inline()));
  readonly headerMessages = computed(() => (this.ready() ? this.routed().parts['header'] : []));
  readonly totalsMessages = computed(() => (this.ready() ? this.routed().parts['totals'] : []));
  readonly lineErrors = computed<ReadonlyMap<string, FieldMessage>>(() => new Map((this.ready() ? this.routed().parts['lines'] : []).map((m) => [m.field!, m])));
  readonly otherErrors = computed(() => (this.ready() ? this.routed().screen.map((m) => m.text).join(' ') : ''));

  /** Paper minus lines, while they differ. */
  readonly difference = computed(() => {
    const [paper, made] = [Decimal.from(this.totalsValue()['totalAmount']), Decimal.from(this.totalsValue()['expected'])];
    const d = paper && made ? paper.minus(made) : null;
    return d && d.compare(Decimal.ZERO) !== 0 ? formatNumber(d.toNumber(), 2) : null;
  });
  /** The paper's GST decides; ours only warns. A supplier may round, so one rupee is no difference. */
  readonly gstWarning = computed(() => {
    const v = this.totalsValue();
    const ours = gstOf(v['goodsAmount'], v['otherAmount'], this.setup()?.gstPercent ?? null);
    const paper = Decimal.from(v['gstAmount']) ?? Decimal.ZERO;
    if (!ours || ours.compare(Decimal.ZERO) === 0 || paper.compare(Decimal.ZERO) === 0 || paper.minus(ours).abs().compare(Decimal.from(1)!) <= 0) return null;
    return { amount: formatNumber(ours.toNumber(), 2), percent: this.setup()!.gstPercent };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['retry', 'save', 'nextPart']));

  private readonly saveKey = newUuid();
  private saved = false;

  constructor() {
    const destroyRef = inject(DestroyRef);
    const free = computed(() => this.ready() && !this.write.locked());
    this.registry.register([
      { id: 'save', label: 'PURCHASE_SAVE', shortcut: this.keys.save, enabled: free, run: () => this.save() },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', shortcut: this.cfKeys.nextPart, enabled: free, run: () => { this.parts.focusNext(this.current()); } },
      { id: 'prevPart', label: 'ACTION_PREV_PART', shortcut: this.cfKeys.prevPart, enabled: free, run: () => { this.parts.focusPrev(this.current()); } },
      {
        id: 'retry', label: 'BILL_RETRY', shortcut: this.keys.retry, enabled: computed(() => !this.write.busy() && !!this.write.lost()),
        run: () => this.post(this.write.lost()!),
      },
    ], { destroyRef });
    afterNextRender(() => {
      this.ready.set(true);
      this.header().focusFirst();
    }, { injector: this.injector });
    // Only for a warning, so a failure is no reason to stop anybody.
    this.api.setup().then((s) => this.setup.set(s), () => this.setup.set(null));

    // Calculated cells and the lines' sum: written as 'system', through the same write path as typing.
    effect(() => {
      if (!this.ready()) return;
      const grid = this.lines();
      const rows = grid.rows();
      untracked(() => {
        let goods = Decimal.ZERO;
        for (const row of rows) {
          const key = grid.keyOf(row);
          if (key === undefined) continue;
          const fine = chargedFine(row)?.toNumber() ?? null;
          if ((row['chargedFineWt'] ?? null) !== fine) grid.setCell(key, 'chargedFineWt', fine, 'system');
          const amount = amountOf(row);
          if (amount !== null && row['amount'] !== amount) grid.setCell(key, 'amount', amount, 'system');
          goods = goods.plus(Decimal.from(amount ?? row['amount']) ?? Decimal.ZERO);
        }
        const goodsAmount = goods.toNumber();
        if (this.totals().value()['goodsAmount'] !== goodsAmount) this.totals().set({ goodsAmount }, 'system');
      });
    });
  }

  private async save(): Promise<void> {
    this.write.error.set(null);
    if (!(await this.parts.flushAll())) return;
    if (!this.parts.submitAll()) return void this.parts.focusFirstInvalid();
    if (!this.lines().rows().length) {
      this.write.error.set(this.text('PURCHASE_NO_LINES'));
      return void this.lines().focusFirst();
    }
    const all = this.parts.saveObj();
    const lines = all.lines as PurchaseSaveRequest['lines'];
    const h = all.header as Row;
    const t = all.totals as Row;
    const some = (row: Row, names: readonly string[]) => Object.fromEntries(names.map((f) => [f, row[f] ?? null]));
    await this.post({
      saveKey: this.saveKey,
      header: some(h, ['supplierId', 'supplierBillNo', 'supplierBillDate', 'payBy', 'note']),
      lines: { add: lines.add.map((l) => some(l, LINE_INPUT)), update: [], delete: [] },
      totals: some(t, ['otherAmount', 'gstAmount', 'roundOff', 'totalAmount']),
    });
  }

  private async post(body: PurchaseSaveRequest): Promise<void> {
    const stored = await this.write.run(body, (b) => this.api.save(b), (answer) => {
      this.saved = true;
      void this.router.navigate(['/purchases', answer.detail.bill.id], { replaceUrl: true });
    });
    // After the messages are under their boxes.
    if (!stored && !this.write.lost()) afterNextRender(() => this.parts.focusFirstInvalid(), { injector: this.injector });
  }

  hasUnsavedChanges(): boolean {
    return !this.saved && (this.write.locked() || (this.ready() && this.parts.dirty()));
  }

  async mayLeave(): Promise<boolean> {
    if (!this.hasUnsavedChanges()) return true;
    if (!this.write.locked()) return this.confirm.discardChanges();
    return this.confirm.ask({ title: 'PURCHASE_UNKNOWN_TITLE', message: 'PURCHASE_UNKNOWN', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
  }

  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedChanges()) event.preventDefault();
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
