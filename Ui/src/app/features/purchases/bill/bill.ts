import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, Decimal, formatNumber, RowKey } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { PurchaseApi, PurchaseDetail, PurchaseLine } from '../purchase-api';
import { BILL_LINES, PURCHASE_REASON, PURCHASE_REASON_LAYOUT } from '../purchase.defs';

type Row = Record<string, unknown>;
export const PURCHASE_KEYS = { tag: 'Alt+T', close: 'Alt+C', cancelBill: 'Alt+X', pay: 'Alt+P', goodsBack: 'Alt+G', save: 'F9' };

const what = (l: PurchaseLine) => `${l.lineNo}. ${l.categoryName} ${l.purityCode}`;
/** Tagged + closed + returned + left are all pieces of the line. */
const left = (l: PurchaseLine) => (l.closedOn ? 0 : l.pieces - l.taggedPieces - l.returnedPieces);

/**
 * One supplier's bill (D27): its lines, how many pieces have a tag, and the pieces. Enter on a line (or Alt+T) opens the tag screen for its
 * next piece. What can't be tagged is closed with a reason; a bill entered by mistake is cancelled while nothing of it is tagged
 * or sent back. Alt+G sends pieces of it back; the returns with pieces of this bill stand below.
 */
@Component({
  selector: 'app-purchase-bill',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './bill.html',
  styleUrl: './bill.scss',
})
export class PurchaseBillPage {
  readonly id = input.required<string>();

  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly session = inject(SessionService);
  private readonly canEdit = this.session.can(Permission.purchaseEdit);
  readonly mayPay = this.session.can(Permission.purchasePay);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = PURCHASE_KEYS;
  readonly def = BILL_LINES;
  readonly reasonEntity = PURCHASE_REASON;
  readonly reasonLayout = PURCHASE_REASON_LAYOUT;

  readonly detail = signal<PurchaseDetail | null>(null);
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly selected = signal<readonly RowKey[]>([]);
  /** What the typed reason is for. */
  readonly asking = signal<'close' | 'cancel' | null>(null);
  readonly reason = signal<Row>({});

  private readonly line = computed(() => this.detail()?.lines.find((l) => l.id === this.selected()[0]) ?? null);
  readonly canTag = computed(() => this.canEdit && !this.detail()?.bill.cancelledOn && !!this.line() && left(this.line()!) > 0);
  readonly canCancel = computed(() => this.canEdit && !!this.detail() && !this.detail()!.bill.cancelledOn && this.detail()!.bill.taggedPieces === 0
    && this.detail()!.bill.returnedPieces === 0);
  readonly canReturn = computed(() => this.session.can(Permission.purchaseReturn) && !!this.detail() && !this.detail()!.bill.cancelledOn
    && this.detail()!.bill.returnedPieces < this.detail()!.bill.pieces);

  /** Whether anything is still due, the pay screen says: it settles the whole account. */
  readonly canPay = computed(() => this.mayPay && !!this.detail() && !this.detail()!.bill.cancelledOn);

  readonly rows = computed<readonly Row[]>(() => (this.detail()?.lines ?? []).map((l) => {
    const rest = Decimal.from(l.netWt)!.minus(Decimal.from(l.taggedNetWt)!).minus(Decimal.from(l.returnedNetWt)!).toNumber();
    return {
      ...l, what: what(l), left: this.detail()!.bill.cancelledOn ? 0 : left(l), leftWt: rest,
      mark: l.closedOn ? this.text('PURCHASE_LINE_CLOSED_MARK', { pieces: l.closedPieces, by: l.closedBy, reason: l.closeReason })
        // Every piece has a tag, but together they are lighter than the bill says.
        : left(l) === 0 && rest > 0.01 * l.pieces ? this.text('PURCHASE_LIGHTER', { weight: formatNumber(rest, 3) }) : '',
    };
  }));
  /** What is odd about a line, under the grid: a column would stand off the screen's right edge. */
  readonly marks = computed(() => this.rows().filter((r) => r['mark']).map((r) => ({ id: r['id'], text: `${r['what']}: ${r['mark']}` })));
  readonly view = computed(() => {
    const d = this.detail();
    if (!d) return null;
    const { bill: b } = d;
    const money = (v: number) => formatNumber(v, 2);
    return {
      no: b.billNo, supplier: b.supplierName, supplierId: b.supplierId, gstin: b.supplierGstin, their: `${b.supplierBillNo} · ${formatDateOnly(b.supplierBillDate)}`,
      entered: `${formatDateOnly(b.enteredOn)} · ${b.enteredBy}`, payBy: b.payBy && formatDateOnly(b.payBy), note: b.note,
      goods: money(b.goodsAmount), other: b.otherAmount ? money(b.otherAmount) : null, round: b.roundOff ? money(b.roundOff) : null, total: money(b.totalAmount),
      gst: b.gstAmount ? { amount: money(b.gstAmount), kind: `PURCHASE_GST_${b.gstKind}` } : null,
      left: b.cancelledOn ? 0 : b.pieces - b.taggedPieces - b.closedPieces - b.returnedPieces, pieces: b.pieces,
      explained: b.returnedPieces && !b.cancelledOn ? { tagged: b.taggedPieces, closed: b.closedPieces, returned: b.returnedPieces, left: b.pieces - b.taggedPieces - b.closedPieces - b.returnedPieces, pieces: b.pieces } : null,
      returns: d.returns.map((r) => ({
        id: r.id, no: r.returnNo, day: formatDateOnly(r.day), pieces: r.pieces, missing: r.missingPieces || '', amount: money(r.amount),
        mark: r.takenBackWith ? this.text('SUPPLIER_TAKEN_BACK_BY', { no: r.takenBackWith }) : '',
      })),
      cancelled: b.cancelledOn ? { day: formatDateOnly(b.cancelledOn), by: b.cancelledBy, reason: b.cancelReason } : null,
      tags: d.tags.map((t) => ({ ...t, gross: formatNumber(t.grossWt, 3), net: formatNumber(t.netWt, 3), cost: t.costAmount == null ? '–' : money(t.costAmount), state: this.text(`TAG_STATUS_${t.status}`) })),
    };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), this.asking() ? ['saveReason', 'back'] : ['tag', 'close', 'pay', 'goodsBack', 'cancelBill']));

  private request = 0;
  private readonly grid = viewChild<CfGrid>('grid');
  private readonly form = viewChild<CfForm>('reasonForm');

  constructor() {
    const destroyRef = inject(DestroyRef);
    const calm = computed(() => !this.busy() && !this.asking());
    this.registry.register([
      { id: 'tag', label: 'PURCHASE_TAG_NEXT', shortcut: this.keys.tag, enabled: computed(() => calm() && this.canTag()), run: () => this.tag() },
      { id: 'close', label: 'PURCHASE_CLOSE_LINE', shortcut: this.keys.close, enabled: computed(() => calm() && this.canTag()), run: () => this.ask('close') },
      { id: 'cancelBill', label: 'PURCHASE_CANCEL', shortcut: this.keys.cancelBill, enabled: computed(() => calm() && this.canCancel()), run: () => this.ask('cancel') },
      { id: 'pay', label: 'SUPPLIER_PAY', shortcut: this.keys.pay, enabled: computed(() => calm() && this.canPay()), run: () => this.pay() },
      { id: 'goodsBack', label: 'RETURN_TITLE', shortcut: this.keys.goodsBack, enabled: computed(() => calm() && this.canReturn()), run: () => this.goodsBack() },
      { id: 'saveReason', label: 'PURCHASE_REASON_SAVE', shortcut: this.keys.save, enabled: computed(() => !!this.asking() && !this.busy()), run: () => this.saveReason() },
      { id: 'back', label: 'BILL_BACK', shortcut: this.cfKeys.cancel, enabled: computed(() => !!this.asking() && !this.busy()), run: () => this.stopAsking() },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    effect(() => {
      const id = Number(this.id());
      untracked(() => void this.load(id));
    });
  }

  /** Enter on a line. */
  activate(row: Row): void {
    this.selected.set([row['id'] as number]);
    if (this.canTag()) this.tag();
  }

  private tag(): void {
    void this.router.navigate(['/stock/tag/new'], { queryParams: { line: this.line()!.id } });
  }

  openTag(id: number): void {
    void this.router.navigate(['/stock/tag', id]);
  }

  private pay(): void {
    const { id, supplierId } = this.detail()!.bill;
    void this.router.navigate(['/purchases/pay'], { queryParams: { supplier: supplierId, bill: id } });
  }

  private goodsBack(): void {
    const { id, supplierId } = this.detail()!.bill;
    void this.router.navigate(['/purchases/return'], { queryParams: { supplier: supplierId, bill: id } });
  }

  openReturn(id: number): void {
    void this.router.navigate(['/purchases/returns', id]);
  }

  openAccount(): void {
    void this.router.navigate(['/purchases/accounts', this.detail()!.bill.supplierId]);
  }

  private ask(what: 'close' | 'cancel'): void {
    this.error.set(null);
    this.reason.set({});
    this.asking.set(what);
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private stopAsking(): void {
    this.asking.set(null);
    this.error.set(null);
    afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
  }

  /** A lost answer leaves the form as it is: the same reason sent again is no second row. */
  private async saveReason(): Promise<void> {
    const form = this.form()!;
    if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
    const reason = String(this.reason()['reason']).trim();
    this.busy.set(true);
    this.error.set(null);
    try {
      this.show(this.asking() === 'close' ? await this.api.closeLine(this.line()!.id, reason) : await this.api.cancel(this.detail()!.bill.id, reason));
      this.stopAsking();
    } catch (error) {
      this.fail(error);
    } finally {
      this.busy.set(false);
    }
  }

  private async load(id: number): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    this.asking.set(null);
    try {
      const detail = await this.api.get(id);
      if (mine !== this.request) return;
      this.error.set(null);
      this.show(detail);
      afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      if (mine === this.request) this.fail(error);
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  /** The line somebody will want next is the first one with pieces left. */
  private show(detail: PurchaseDetail): void {
    this.detail.set(detail);
    const next = detail.lines.find((l) => left(l) > 0) ?? detail.lines[0];
    this.selected.set(next ? [next.id] : []);
  }

  private fail(error: unknown): void {
    const failure = failureOf(error);
    this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('CASH_NO_ANSWER')));
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
