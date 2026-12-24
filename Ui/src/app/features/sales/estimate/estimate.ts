import { DOCUMENT, Location } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router, RouterLink } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, formatNumber, GridDef } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { MessageService } from '../../../core/services/message.service';
import { PageTitle } from '../../../core/services/page-title';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { BILL_LINES, BILL_OLD_GOLD } from '../bill/bill.entity';
import { BillPrintService } from '../bill-print/bill-print.service';
import { PaperSize } from '../bill-print/print-model';
import { failureOf, SalesApi, serverErrorText } from '../sales-api';
import { estimateAsPrint, EstimateDto } from './estimate-model';

/**
 * Keys of this screen; the rest comes from CF_KEYMAP. "Turn into bill" is Alt+I and NOT F9: F9 posts on the counter this
 * key opens, so a quick second F9 would go on into the post there. Alt+I means nothing on the counter, however long it is
 * held down.
 */
export const ESTIMATE_KEYS = { toBill: 'Alt+I', estimates: 'Alt+O', print: 'Ctrl+P', retry: 'Alt+R' };

/** The counter's columns, with the piece's name after its tag. */
const LINES: GridDef = {
  ...BILL_LINES, editable: false,
  entity: { ...BILL_LINES.entity, fields: [...BILL_LINES.entity.fields, { name: 'itemName', label: 'ESTIMATE_ITEM', type: 'text', access: 'read' }] },
  columns: [
    BILL_LINES.columns![0], { field: 'itemName', width: 180, sortable: false, filterable: false }, ...BILL_LINES.columns!.slice(1),
  ],
};

/** One estimate as it was saved (D19). Read-only: a changed offer is a new estimate. Print it, or start a bill from it. */
@Component({
  selector: 'app-estimate',
  imports: [CfBanner, CfGrid, CfStatusBar, MatIcon, MsgPipe, RouterLink],
  templateUrl: './estimate.html',
  styleUrl: './estimate.scss',
})
export class EstimatePage {
  /** Route parameter. */
  readonly id = input.required<string>();

  private readonly api = inject(SalesApi);
  private readonly printer = inject(BillPrintService);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly pageTitle = inject(PageTitle);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly estimateKeys = ESTIMATE_KEYS;
  readonly canBill = inject(SessionService).can(Permission.salesBill);

  readonly lineDef = LINES;
  readonly goldDef: GridDef = { ...BILL_OLD_GOLD, editable: false };

  readonly estimate = signal<EstimateDto | null>(null);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  /** Payments typed on the counter are not part of an estimate: said once, right after saving. */
  readonly paidNotSaved = signal(paidOf(inject(Location).getState()));

  readonly papers: readonly PaperSize[] = ['A4', 'A5'];
  readonly paperSize = signal<PaperSize>(this.printer.size());
  readonly printing = signal(false);

  readonly head = computed(() => {
    const e = this.estimate();
    return e && { date: formatDateOnly(e.estimateDate), validUntil: formatDateOnly(e.validUntil), pan: e.panNeededAbove === null ? null : money(e.panNeededAbove) };
  });
  readonly totals = computed(() => {
    const t = this.estimate()?.totals;
    return t && {
      interState: t.isInterState, hasOldGold: t.oldGoldTotal !== 0, taxable: money(t.taxableTotal), cgst: money(t.cgstTotal), sgst: money(t.sgstTotal),
      igst: money(t.igstTotal), invoice: money(t.invoiceTotal), oldGold: money(t.oldGoldTotal), roundOff: money(t.roundOff), net: money(t.netPayable),
    };
  });

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['retry', 'toBill', 'print', 'estimates', 'nextBill']));

  private readonly panel = viewChild<ElementRef<HTMLElement>>('panel');
  /** Raised for every estimate asked for, and on leaving: a late answer is dropped. */
  private shown = 0;

  constructor() {
    const destroyRef = inject(DestroyRef);
    const ready = computed(() => !!this.estimate() && !this.printing());
    this.registry.register([
      ...(this.canBill ? [
        { id: 'toBill', label: 'ESTIMATE_TO_BILL', enabled: ready, shortcut: ESTIMATE_KEYS.toBill, run: () => this.toBill() },
        { id: 'nextBill', label: 'BILL_NEXT', enabled: signal(true), shortcut: this.keys.newRecord,
          run: () => { void this.router.navigate(['/sales/bill', 'new']); } },
      ] : []),
      // Always claimed, as on the counter: Ctrl+P never prints the screen.
      { id: 'print', label: 'BILL_PRINT', enabled: signal(true), shortcut: ESTIMATE_KEYS.print, run: () => this.print() },
      { id: 'estimates', label: 'ESTIMATES_TITLE', enabled: signal(true), shortcut: ESTIMATE_KEYS.estimates,
        run: () => { void this.router.navigate(['/sales/estimates']); } },
      { id: 'retry', label: 'BILL_RETRY', enabled: computed(() => !!this.error() && !this.loading()), shortcut: ESTIMATE_KEYS.retry,
        run: () => { void this.load(Number(this.id())); } },
    ], { destroyRef });

    effect(() => {
      const id = Number(this.id());
      untracked(() => void this.load(id));
    });
    effect(() => {
      const no = this.estimate()?.estimateNo;
      this.pageTitle.show(this, no ? this.text('ESTIMATE_TITLE_NO', { no }) : null);
    });

    // The browser's own print menu gives one line, never the screen (styles.scss, shared with the counter).
    const body = inject(DOCUMENT).body;
    body.classList.add('cf-bill-screen');
    effect(() => body.style.setProperty('--cf-print-fallback', JSON.stringify(this.text('ESTIMATE_PRINT_USE_BUTTON'))));
    destroyRef.onDestroy(() => {
      this.shown++;
      this.pageTitle.clear(this);
      body.classList.remove('cf-bill-screen');
      body.style.removeProperty('--cf-print-fallback');
    });
  }

  private async load(id: number) {
    const mine = ++this.shown;
    this.estimate.set(null);
    this.error.set(null);
    this.loading.set(true);
    try {
      const estimate = await this.api.estimate(id);
      if (mine !== this.shown) return;
      this.estimate.set(estimate);
      // The heading, not a button: a scanner's Enter must not press anything.
      afterNextRender(() => this.panel()?.nativeElement.focus(), { injector: this.injector });
    } catch (error) {
      if (mine !== this.shown) return;
      const failure = failureOf(error);
      this.error.set(failure.unknown || !failure.messages.length
        ? serverErrorText(failure) ?? this.text('BILL_NO_ANSWER') : failure.messages.map((m) => m.text).join(' '));
    } finally {
      if (mine === this.shown) this.loading.set(false);
    }
  }

  /** Opens the counter with this estimate. Nothing is written there until Hold or F9. */
  toBill() {
    void this.router.navigate(['/sales/bill', 'new'], { queryParams: { estimate: this.id() } });
  }

  setPaper(size: PaperSize) {
    this.paperSize.set(size);
    this.printer.setSize(size);
  }

  async print(): Promise<void> {
    if (!this.canBill) return this.messages.showCode('ESTIMATE_PRINT_NOT_ALLOWED');
    const estimate = this.estimate();
    if (!estimate || this.printing()) return;
    const mine = this.shown;
    this.printing.set(true);
    try {
      await this.printer.load();
      const data = await this.api.estimatePrint(estimate.id);
      if (mine !== this.shown) return; // gone to another screen: no print dialog over it
      await this.printer.print(estimateAsPrint(data), this.paperSize());
    } catch {
      if (mine === this.shown) this.messages.showCode('ESTIMATE_PRINT_FAILED'); // no copies are counted: just press again
    } finally {
      this.printing.set(false);
      if (mine === this.shown) afterNextRender(() => this.panel()?.nativeElement.focus(), { injector: this.injector });
    }
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}

const money = (value: unknown): string => formatNumber(value, 2);
/** Navigation state set by the counter (Bill.showEstimate); anything else there is not ours. */
function paidOf(state: unknown): string | null {
  const paid = (state as { paidNotSaved?: unknown } | null)?.paidNotSaved;
  return typeof paid === 'string' ? paid : null;
}
