import { DOCUMENT } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { istTime } from '../../../core/data/ist-time';
import { OneWrite } from '../../../core/data/one-write';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgEnPipe } from '../../../shared/pipes/msg-en.pipe';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { printNode } from '../../../shared/print-node';
import { amountInWords } from '../../sales/bill-print/amount-in-words';
import { moneyText } from '../../sales/bill-print/print-model';
import { CORRECT_FORM, CORRECT_LAYOUT } from '../../udhaar/udhaar.defs';
import { money } from '../../udhaar/udhaar-text';
import { PurchaseApi, SupplierPayment, SupplierPaymentAnswer } from '../purchase-api';
import { debtText, supplierBalance } from '../supplier-text';

type Row = Record<string, unknown>;
export const PAYMENT_KEYS = { print: 'Ctrl+P', takeBack: 'Alt+X', send: 'F9', account: 'Alt+U' };

/**
 * One payment to a supplier as stored (D27), and its voucher on A5 (Ctrl+P), in English (D9). The supplier signs a line that names amount
 * AND mode: who was paid by bank would have to sign for cash. Every print is counted before it opens, as a receipt's (D24).
 *
 * A payment is never changed. Alt+X takes the whole of it back with its exact opposite: a mistake, or a cheque that bounced.
 */
@Component({
  selector: 'app-supplier-payment',
  imports: [CfBanner, CfForm, CfStatusBar, MatIcon, MsgEnPipe, MsgPipe],
  templateUrl: './payment.html',
  styleUrl: './payment.scss',
})
export class SupplierPaymentView {
  /** From the route. */
  readonly id = input.required<string>();

  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = PAYMENT_KEYS;
  readonly mayPay = inject(SessionService).can(Permission.purchasePay);
  readonly entity = CORRECT_FORM;
  readonly layout = CORRECT_LAYOUT;

  readonly payment = signal<SupplierPayment | null>(null);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly printing = signal(false);
  /** The copy on the paper, only while it prints. */
  readonly copy = signal<{ n: number; at: string; by: string } | null>(null);
  readonly takingBack = signal(false);
  readonly note = signal<Row>({});
  /** Without an answer the form stays locked and F9 sends the same correction again, with the same key. */
  readonly write = new OneWrite<{ saveKey: string; note: string }>(['note'], () => this.text('BILL_NO_ANSWER'));

  readonly canTakeBack = computed(() => {
    const p = this.payment();
    return this.mayPay && !!p && !p.correctsId && !p.correctedById && !this.takingBack() && !this.printing();
  });
  readonly view = computed(() => {
    const p = this.payment();
    if (!p) return null;
    const valid = !p.correctsNo && !p.correctedByNo;
    return {
      no: p.paymentNo, date: formatDateOnly(p.day), seller: p.seller, name: p.supplierName, phone: p.supplierPhone, gstin: p.supplierGstin,
      title: p.correctsNo ? 'PRINT_VOUCHER_BACK' : 'PRINT_VOUCHER', line: p.correctsNo ? 'PRINT_VOUCHER_BACK_FROM' : 'RECEIPT_TO',
      correctsNo: p.correctsNo, correctedByNo: p.correctedByNo,
      amount: money(p.amount), words: amountInWords(moneyText(p.amount)), mode: `PAY_MODE_${p.mode}`, reference: p.reference,
      chequeDate: p.chequeDate && formatDateOnly(p.chequeDate), note: p.note,
      parts: p.parts.map((x) => ({ id: x.entryId, doc: debtText(x, this.english), theirs: x.supplierBillNo, amount: money(x.amount) })),
      balance: supplierBalance(p.balanceAfter, this.english), by: p.createdBy, at: istTime(p.createdAt),
      // Nobody signs for money that was taken back.
      sign: valid ? `PRINT_VOUCHER_RECEIVED_${p.mode}` : null,
    };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(),
    this.takingBack() ? ['sendBack', 'cancelBack'] : [...(this.mayPay ? ['print', 'nextPayment'] : []), 'account', ...(this.canTakeBack() ? ['takeBack'] : [])]));

  private saveKey = newUuid();
  private request = 0;
  private readonly paper = viewChild<ElementRef<HTMLElement>>('paper');
  private readonly form = viewChild<CfForm>('form');

  constructor() {
    const destroyRef = inject(DestroyRef);
    const calm = computed(() => !this.takingBack() && !this.write.locked());
    this.registry.register([
      { id: 'print', label: 'BILL_PRINT', shortcut: this.keys.print, enabled: computed(() => this.mayPay && !!this.payment() && !this.printing() && calm()), run: () => this.print() },
      { id: 'nextPayment', label: 'SUPPLIER_PAY_NEXT', shortcut: this.cfKeys.newRecord, enabled: computed(() => this.mayPay && calm()), run: () => { void this.router.navigate(['/purchases/pay']); } },
      {
        id: 'account', label: 'SUPPLIER_ACCOUNT_TITLE', shortcut: this.keys.account, enabled: computed(() => !!this.payment() && calm()),
        run: () => { void this.router.navigate(['/purchases/accounts', this.payment()!.supplierId]); },
      },
      { id: 'takeBack', label: 'SUPPLIER_TAKE_BACK', shortcut: this.keys.takeBack, enabled: this.canTakeBack, run: () => this.start() },
      { id: 'sendBack', label: 'SUPPLIER_TAKE_BACK', shortcut: this.keys.send, enabled: computed(() => this.takingBack() && !this.write.busy()), run: () => this.takeBack() },
      { id: 'cancelBack', label: 'BILL_BACK', shortcut: this.cfKeys.cancel, enabled: computed(() => this.takingBack() && !this.write.locked()), run: () => this.takingBack.set(false) },
    ], { destroyRef });
    // The browser's own print menu gives one line, never the voucher: that print would not be counted (styles.scss).
    const body = inject(DOCUMENT).body;
    body.classList.add('cf-bill-screen');
    effect(() => body.style.setProperty('--cf-print-fallback', JSON.stringify(this.text('PAYMENT_PRINT_USE_BUTTON'))));
    destroyRef.onDestroy(() => {
      this.request++;
      body.classList.remove('cf-bill-screen');
      body.style.removeProperty('--cf-print-fallback');
    });
    effect(() => {
      const id = Number(this.id());
      untracked(() => void this.load(id));
    });
  }

  private async load(id: number): Promise<void> {
    const mine = ++this.request;
    this.error.set(null);
    this.takingBack.set(false);
    this.saveKey = newUuid();
    // Navigation state of the pay screen: the key was used before for another payment, and this is that one.
    this.notice.set((history.state as { paymentDifferent?: unknown } | null)?.paymentDifferent === true ? this.text('SUPPLIER_PAYMENT_DIFFERENT') : null);
    try {
      const payment = await this.api.payment(id);
      if (mine === this.request) this.payment.set(payment);
    } catch (error) {
      if (mine !== this.request) return;
      this.payment.set(null);
      this.error.set(this.failureText(error));
    }
  }

  async print(): Promise<void> {
    const payment = this.payment();
    if (!payment || this.printing()) return;
    const mine = this.request; // another payment, or another page, makes it move
    this.printing.set(true);
    this.error.set(null);
    try {
      const print = await this.api.print(payment.id);
      if (mine !== this.request) return; // never a dialog over another payment; the copy stays counted
      this.payment.set(print.payment); // as it is now: it may have been taken back meanwhile
      this.copy.set({ n: print.copyNo, at: istTime(print.printedAt), by: print.printedBy });
      // The paper needs its copy number before it is cloned for the printer: wait for Angular to draw it.
      await new Promise<void>((drawn) => afterNextRender(() => drawn(), { injector: this.injector }));
      try {
        await printNode(this.paper()!.nativeElement);
      } catch {
        this.error.set(this.text('BILL_PRINT_FAILED', { n: print.copyNo }));
      }
    } catch (error) {
      if (mine !== this.request) return;
      // No answer: nothing was printed. The copy may be counted, then the next one says "Reprint": never the other way round.
      this.error.set(failureOf(error).unknown ? this.text('BILL_PRINT_NO_ANSWER') : this.failureText(error));
    } finally {
      this.copy.set(null);
      this.printing.set(false);
    }
  }

  private start(): void {
    this.note.set({});
    this.write.error.set(null);
    this.write.inline.set([]);
    this.takingBack.set(true);
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private async takeBack(): Promise<void> {
    let body = this.write.lost();
    if (!body) {
      const form = this.form()!;
      if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
      body = { saveKey: this.saveKey, note: String(this.note()['note']).trim() };
    }
    const id = this.payment()!.id;
    let answer: SupplierPaymentAnswer | null = null;
    if (await this.write.run(body, (b) => this.api.takeBack(id, b), (a) => { answer = a; })) {
      const { payment, different } = answer!;
      return void this.router.navigate(['/purchases/payments', payment.id], { state: { paymentDifferent: different } });
    }
    if (this.write.lost() || this.write.inline().length) return;
    // Refused, most likely because it was already taken back: show it as it is now, with the reason.
    const reason = this.write.error();
    await this.load(id);
    this.error.set(reason);
  }

  private readonly text = (code: string, params?: Record<string, unknown>): string => this.messages.resolve(code, params).text;

  private readonly english = (code: string, params?: Record<string, unknown>): string => this.messages.resolveEnglish(code, params);

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('BILL_NO_ANSWER'));
  }
}
