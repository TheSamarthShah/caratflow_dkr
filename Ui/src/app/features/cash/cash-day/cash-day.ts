import { Component, computed, DestroyRef, effect, ElementRef, inject, input, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { formatNumber } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfStatusBar } from '@cf/ui/shell';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { istTime } from '../../../core/data/ist-time';
import { MessageService } from '../../../core/services/message.service';
import { printNode } from '../../../shared/print-node';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { MsgEnPipe } from '../../../shared/pipes/msg-en.pipe';
import { CashApi, CashDayReport, CashEntry, supplierCashText } from '../cash-api';
import { NOTES } from '../cash.defs';

export const DAY_KEYS = { print: 'Ctrl+P' };

const money = (v: number | null | undefined): string => (v == null ? '' : formatNumber(v, 2));
const signed = (v: number): string => (v > 0 ? `+${money(v)}` : money(v));

/**
 * One day of the day close (D21, cash.view): every count (the first one too), the closing, every cash entry with its marks,
 * and a one-page print (Ctrl+P, the shared print helper) with room for two signatures.
 */
@Component({
  selector: 'app-cash-day',
  imports: [CfBanner, CfStatusBar, MatIcon, MsgPipe, MsgEnPipe],
  templateUrl: './cash-day.html',
  styleUrl: './cash-day.scss',
})
export class CashDayView {
  private readonly api = inject(CashApi);
  private readonly messages = inject(MessageService);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = DAY_KEYS;
  readonly branch = inject(SessionService).session()?.branchName ?? '';
  /** From the route (`cash/days/:day`), 'YYYY-MM-DD'. */
  readonly day = input.required<string>();

  readonly report = signal<CashDayReport | null>(null);
  readonly error = signal<string | null>(null);
  readonly printing = signal(false);
  readonly notes = NOTES;
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['print']));
  private readonly paper = viewChild<ElementRef<HTMLElement>>('paper');

  readonly view = computed(() => {
    const r = this.report();
    if (!r) return null;
    const row = r.row;
    return {
      days: row.fromDay === row.businessDay ? formatDateOnly(row.businessDay) : `${formatDateOnly(row.fromDay)} – ${formatDateOnly(row.businessDay)}`,
      limit: money(r.limit),
      counts: r.counts.map((k) => ({
        no: k.countNo, by: k.createdBy, at: istTime(k.createdAt), notes: NOTES.map((n) => (k as unknown as Record<string, number>)[`notes${n}`]),
        coins: money(k.coins), counted: money(k.counted), opening: money(k.opening), late: signed(k.late), billsCash: money(k.billsCash),
        refundsCash: money(k.refundsCash), otherIn: money(k.otherIn), otherOut: money(k.otherOut),
        receiptsIn: k.receiptsIn ? money(k.receiptsIn) : null, receiptsOut: k.receiptsOut ? money(k.receiptsOut) : null,
        suppliersOut: k.suppliersOut ? money(k.suppliersOut) : null, suppliersIn: k.suppliersIn ? money(k.suppliersIn) : null, expected: money(k.expected),
        difference: signed(k.difference), used: r.closing?.countId === k.id,
        card: `${money(k.cardTotal)} / ${k.cardSlip == null ? '–' : money(k.cardSlip)}`, upi: `${money(k.upiTotal)} / ${k.upiSlip == null ? '–' : money(k.upiSlip)}`,
        bank: money(k.bankTotal), cheque: money(k.chequeTotal),
      })),
      closing: r.closing && {
        by: r.closing.createdBy, at: istTime(r.closing.createdAt), reason: r.closing.reason, takenOut: money(r.closing.takenOut),
        stays: money(r.closing.carriedForward),
      },
      entries: r.entries.map((e) => ({ ...e, time: istTime(e.createdAt), amountText: `${e.direction === 'IN' ? '+' : '−'}${money(e.amount)}`, marks: this.marks(e) })),
      suppliers: r.suppliers.map((p) => ({
        ...p, key: `${p.isMoneyBack ? 'm' : 'p'}${p.id}`, time: istTime(p.createdAt), amountText: `${p.amount < 0 ? '−' : '+'}${money(Math.abs(p.amount))}`,
        marks: [
          p.isMoneyBack || p.amount > 0 ? this.messages.resolveEnglish(supplierCashText(p)) : null,
          p.afterFirstCount ? this.messages.resolveEnglish('CASH_MARK_AFTER_FIRST_COUNT') : null,
          p.afterClosing ? this.messages.resolveEnglish('CASH_MARK_AFTER_CLOSING') : null,
        ].filter(Boolean).join(' · '),
      })),
    };
  });

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'print', label: 'CASH_PRINT', shortcut: this.keys.print, enabled: computed(() => !!this.report() && !this.printing()), run: () => this.print() },
    ], { destroyRef });
    effect(() => {
      const day = this.day();
      untracked(() => void this.load(day));
    });
  }

  async print(): Promise<void> {
    const paper = this.paper();
    if (!paper || this.printing()) return;
    this.printing.set(true);
    try {
      await printNode(paper.nativeElement);
    } finally {
      this.printing.set(false);
    }
  }

  private async load(day: string) {
    try {
      this.report.set(await this.api.report(day));
      this.error.set(null);
    } catch (error) {
      const failure = failureOf(error);
      this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('CASH_NO_ANSWER')));
    }
  }

  /** On the paper, so English (D9). */
  private marks(e: CashEntry): string {
    return [
      e.correctsId ? this.messages.resolveEnglish('CASH_MARK_CORRECTS', { id: e.correctsId }) : null,
      e.correctedById ? this.messages.resolveEnglish('CASH_MARK_CORRECTED', { id: e.correctedById }) : null,
      e.closingId ? this.messages.resolveEnglish('CASH_MARK_AT_CLOSING') : null,
      e.afterFirstCount ? this.messages.resolveEnglish('CASH_MARK_AFTER_FIRST_COUNT') : null,
      e.afterClosing ? this.messages.resolveEnglish('CASH_MARK_AFTER_CLOSING') : null,
    ].filter(Boolean).join(' · ');
  }

  text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
