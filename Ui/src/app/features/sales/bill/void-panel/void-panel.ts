import { afterNextRender, Component, computed, inject, Injector, input, output, signal, viewChild } from '@angular/core';
import { cellKey, Decimal, FieldMessage, formatNumber, RowKey } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { ApiMessage } from '../../../../core/models/api.model';
import { MessageService } from '../../../../core/services/message.service';
import { MsgPipe } from '../../../../shared/pipes/msg.pipe';
import { BillOnAccount, InvoiceDto, num, Row, VoidRequest } from '../bill-model';
import { VOID_FORM, VOID_FORM_OLD_GOLD, VOID_REFUNDS } from './void.entity';

/** A void as typed, without the bill's version (the screen adds it). */
export type VoidInput = Omit<VoidRequest, 'rowVersion'>;

/**
 * The void panel of a POSTED bill (D18 "Void"): the reason, the refunds (filled from the payments, editable, any mode),
 * the old-gold confirmation, and two warnings that never block. A presenter: it never calls the API. The bill screen
 * owns the keys (F4 opens and confirms, Esc goes back), sends the void, and hands the server's refusals back here.
 *
 * Money in the browser: two exact Decimal SUMS (cash refunded, cash paid) for the "more cash back" warning, nothing
 * rounded. The server checks the refunds against what was paid to the paisa.
 */
@Component({
  selector: 'app-void-panel',
  imports: [CfForm, CfGrid, CfBanner, MsgPipe],
  templateUrl: './void-panel.html',
  styleUrl: './void-panel.scss',
})
export class VoidPanel {
  readonly bill = input.required<InvoiceDto>();
  /** Today in India ('YYYY-MM-DD'), for the "earlier month" warning. */
  readonly today = input.required<string>();
  /** The server's refusal of the last try: each message to its field, the rest listed here. */
  readonly messages = input<readonly ApiMessage[]>([]);
  /** A bill with a rest on udhaar (D24): how its account stands. 'unknown': it could not be read. */
  readonly account = input<BillOnAccount | 'unknown' | null>(null);
  /** The key that confirms (shown on the button). */
  readonly confirmKey = input.required<string>();
  readonly confirm = output<void>();
  readonly back = output<void>();

  private readonly text = inject(MessageService);
  private readonly injector = inject(Injector);
  private readonly form = viewChild.required<CfForm>('form');
  private readonly refunds = viewChild.required<CfGrid>('refunds');

  readonly refundDef = VOID_REFUNDS;
  readonly hasOldGold = computed(() => this.bill().totals.oldGoldTotal !== 0);
  readonly formDef = computed(() => (this.hasOldGold() ? VOID_FORM_OLD_GOLD : VOID_FORM));
  readonly formValue = signal<Row>({});
  readonly hasPayments = computed(() => this.bill().payments.length > 0);
  /** The grid starts empty: the refunds are NEW rows (below), so the grid checks them like typed ones. */
  readonly noRows: readonly Row[] = [];
  readonly paid = computed(() => money(this.bill().totals.paidTotal));
  /**
   * What the void does to the customer's account: the rest goes off it, and money received for it stays as credit. Never
   * handed back here: only what was paid at the counter is a refund.
   */
  readonly accountTexts = computed(() => {
    const a = this.account();
    if (a === null) return [];
    if (a === 'unknown') return [this.text.resolve('VOID_UDHAAR_UNKNOWN').text];
    const after = Decimal.from(a.balanceAfterVoid)!;
    const code = after.isZero() ? 'VOID_UDHAAR_EVEN' : after.compare(Decimal.ZERO) > 0 ? 'VOID_UDHAAR_OWES' : 'VOID_UDHAAR_CREDIT';
    return [
      this.text.resolve(a.received ? 'VOID_UDHAAR_RECEIVED' : 'VOID_UDHAAR_REST', { rest: money(a.rest), received: money(a.received) }).text,
      this.text.resolve(code, { amount: money(after.abs().toNumber()) }).text,
    ];
  });
  readonly oldGold = computed(() => money(this.bill().totals.oldGoldTotal));

  constructor() {
    // After the first render the grid exists: the original payments go in as new rows, same mode and amount, an EMPTY
    // reference (the refund has its own). New, not given through `rows`: cf-grid trusts untouched rows from its input
    // and validates only new and changed ones, and a UPI refund must not slip through without its reference.
    afterNextRender(() => {
      for (const p of this.bill().payments) this.refunds().addRow({ mode: p['mode'], amount: p['amount'], reference: null }, 'system');
      this.rendered.set(true);
    });
  }

  /** The grid's row keys in the order they were sent: the server names a refund by its index. */
  private readonly sentKeys = signal<readonly RowKey[]>([]);
  private readonly routed = computed(() => {
    const form: FieldMessage[] = [];
    const cells = new Map<string, FieldMessage>();
    const other: string[] = [];
    for (const m of this.messages()) {
      const path = /^refunds\[(\d+)\]\.(\w+)$/.exec(m.field ?? '');
      const key = path ? this.sentKeys()[Number(path[1])] : undefined;
      if (path && key !== undefined) {
        const cell = cellKey(key, path[2]);
        cells.set(cell, { code: m.code, text: m.text, field: cell, displayType: 'INLINE' });
      } else if (m.field === 'reason' || m.field === 'oldGoldReturned') {
        form.push({ code: m.code, text: m.text, field: m.field, displayType: 'INLINE' });
      } else {
        other.push(m.text);
      }
    }
    return { form, cells, other };
  });
  readonly formMessages = computed(() => this.routed().form);
  readonly refundErrors = computed(() => this.routed().cells);
  readonly otherMessages = computed(() => this.routed().other);

  /**
   * The grid has its rows only after the first render (its required `rows` input is bound in the same pass that would
   * read it): until then the cash warning waits. afterNextRender runs once, after Angular has rendered this view.
   */
  private readonly rendered = signal(false);

  /**
   * What is wrong in the refunds, as TEXT: a cell shows its error only as a red border and a tooltip, which a cashier
   * on the keyboard never sees. One line per error the grid shows (after a check, plus the server's), row number first.
   */
  readonly refundErrorTexts = computed(() => {
    if (!this.rendered() || !this.hasPayments()) return [];
    const grid = this.refunds();
    const keys: readonly (RowKey | undefined)[] = grid.rows().map((r) => grid.keyOf(r));
    return grid.errors().map((e) => this.text.resolve('VOID_REFUND_ROW_ERROR', {
      row: keys.indexOf(e.rowKey) + 1, field: e.label, message: e.text,
    }).text);
  });

  /** Warn, never block: the cashier may still void. */
  readonly warnings = computed(() => {
    const out: string[] = [];
    // 'YYYY-MM' strings compare in calendar order.
    if (this.bill().invoiceDate.slice(0, 7) < this.today().slice(0, 7)) out.push(this.text.resolve('VOID_WARN_EARLIER_MONTH').text);
    if (!this.rendered()) return out;
    const refunded = cashOf(this.refunds().rows());
    const paid = cashOf(this.bill().payments);
    if (refunded.compare(paid) > 0) {
      out.push(this.text.resolve('VOID_WARN_MORE_CASH', { refunded: money(refunded.toNumber()), paid: money(paid.toNumber()) }).text);
    }
    return out;
  });

  /**
   * Esc from inside a field. The registry leaves plain keys to a field while the user types in it, so the screen's Esc
   * (cancelVoid) never sees this one: the panel hands it on as its Back output. An editor that used Esc itself (a cell
   * edit taken back, an open dropdown closed) has marked it handled, and then nothing more happens.
   */
  escape(event: Event): void {
    if (event.defaultPrevented) return;
    event.preventDefault();
    this.back.emit();
  }

  /** The reason first: the refunds are usually right as filled. */
  focusFirst(): void {
    afterNextRender(() => this.form().focusFirst(), { injector: this.injector });
  }

  /**
   * What to send, or null when something is missing (the form and grid then show it, the panel lists the refund errors
   * as text, and the cursor goes to the first field or cell with an error). Ends an
   * open cell edit first. Blank lines (no amount) are left out; the server says if the sum is then wrong.
   */
  request(): VoidInput | null {
    const formOk = this.form().submit();
    const gridOk = this.refunds().submit();
    if (!formOk) {
      this.form().focusFirst();
      return null;
    }
    if (!gridOk) {
      // The cell that is wrong (e.g. a UPI refund without its reference), not the first cell, which is usually fine.
      if (!this.refunds().focusFirstError()) this.refunds().focusFirst();
      return null;
    }
    const grid = this.refunds();
    const rows = grid.rows().filter((r) => num(r['amount']) !== null);
    this.sentKeys.set(rows.map((r) => grid.keyOf(r)!));
    const value = this.formValue();
    return {
      reason: String(value['reason'] ?? '').trim(),
      refunds: rows.map((r) => ({
        mode: String(r['mode']), amount: num(r['amount'])!, reference: (r['reference'] as string | null | undefined)?.trim() || null,
      })),
      oldGoldReturned: value['oldGoldReturned'] === true,
    };
  }
}

/** Exact sum of the CASH rows' amounts. */
function cashOf(rows: readonly Row[]): Decimal {
  return rows
    .filter((r) => r['mode'] === 'CASH' && num(r['amount']) !== null)
    .reduce((sum, r) => sum.plus(Decimal.from(num(r['amount']))!), Decimal.ZERO);
}

const money = (value: unknown): string => formatNumber(value, 2);
