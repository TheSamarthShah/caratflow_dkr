import { DOCUMENT } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router, RouterLink } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, FieldMessage } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { istTime } from '../../../core/data/ist-time';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgEnPipe } from '../../../shared/pipes/msg-en.pipe';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { printNode } from '../../../shared/print-node';
import { amountInWords } from '../../sales/bill-print/amount-in-words';
import { moneyText } from '../../sales/bill-print/print-model';
import { Receipt, UdhaarApi } from '../udhaar-api';
import { CORRECT_FORM, CORRECT_LAYOUT } from '../udhaar.defs';
import { balanceText, dec, docText, money } from '../udhaar-text';

type Row = Record<string, unknown>;

export const RECEIPT_VIEW_KEYS = { print: 'Ctrl+P', correct: 'Alt+X', send: 'F9', account: 'Alt+U' };

/**
 * One receipt as stored (D24): what the shop gives the customer, printed on A5 with Ctrl+P. Everything on it, the balance
 * too, is what was true when it was written, so a print in a year says the same. The paper is English in every language (D9).
 *
 * The server counts every print BEFORE it opens (migration 129): the first says "Original", later ones "Reprint, copy N", so an
 * old receipt can't be handed out for new money. The browser's own print menu gives one line instead of the receipt.
 *
 * A receipt is never changed. Alt+X takes the whole one back with its exact opposite, which has its own number; only the
 * reason is asked. A bounced cheque is corrected the same way.
 */
@Component({
  selector: 'app-receipt-view',
  imports: [CfBanner, CfForm, CfStatusBar, MatIcon, MsgEnPipe, MsgPipe, RouterLink],
  templateUrl: './receipt-view.html',
  styleUrl: './receipt-view.scss',
})
export class ReceiptView {
  /** From the route. */
  readonly id = input.required<string>();

  private readonly api = inject(UdhaarApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly session = inject(SessionService);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = RECEIPT_VIEW_KEYS;
  readonly mayReceive = this.session.can(Permission.udhaarReceive);
  private readonly mayCorrect = this.session.can(Permission.udhaarCorrect);

  readonly entity = CORRECT_FORM;
  readonly layout = CORRECT_LAYOUT;
  readonly receipt = signal<Receipt | null>(null);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly printing = signal(false);
  /** The copy on the paper, only while it prints. */
  readonly copy = signal<{ n: number; at: string; by: string } | null>(null);
  readonly busy = signal(false);
  readonly correcting = signal(false);
  /** A correction without an answer: F9 sends the same one again, with the same key. */
  readonly lost = signal(false);
  readonly note = signal<Row>({});
  readonly noteMessages = signal<readonly FieldMessage[]>([]);

  readonly canCorrect = computed(() => {
    const r = this.receipt();
    return this.mayCorrect && !!r && !r.correctsId && !r.correctedById && !this.correcting() && !this.busy();
  });
  readonly view = computed(() => {
    const r = this.receipt();
    if (!r) return null;
    return {
      no: r.receiptNo, date: formatDateOnly(r.receiptDate), seller: r.seller, name: r.partyName, phone: r.partyPhone,
      title: r.correctsNo ? 'RECEIPT_CORRECTION' : r.kind === 'PAID_BACK' ? 'PAY_BACK_PRINT_TITLE' : 'RECEIPT_PRINT_TITLE',
      line: r.direction === 'IN' ? 'RECEIPT_FROM' : 'RECEIPT_TO',
      correctsNo: r.correctsNo, correctedByNo: r.correctedByNo,
      amount: money(r.amount), words: amountInWords(moneyText(r.amount)), mode: `PAY_MODE_${r.mode}`, reference: r.reference, note: r.note,
      parts: r.parts.map((p) => ({ id: p.entryId, doc: docText(p, this.english), since: formatDateOnly(p.since), amount: money(p.amount) })),
      balance: balanceText(dec(r.balanceAfter), this.english), by: r.createdBy, at: istTime(r.createdAt),
    };
  });

  readonly statusKeys = computed(() => keyHints(this.registry.actions(),
    this.correcting() ? ['sendCorrection', 'cancelCorrection'] : [...(this.mayReceive ? ['print'] : []), 'nextReceipt', 'account', ...(this.canCorrect() ? ['correct'] : [])]));

  private receiptKey = newUuid();
  private request = 0;
  private readonly paper = viewChild<ElementRef<HTMLElement>>('paper');
  private readonly form = viewChild<CfForm>('form');

  constructor() {
    const destroyRef = inject(DestroyRef);
    const calm = computed(() => !this.correcting() && !this.busy());
    this.registry.register([
      { id: 'print', label: 'BILL_PRINT', shortcut: this.keys.print, enabled: computed(() => this.mayReceive && !!this.receipt() && !this.printing()), run: () => this.print() },
      { id: 'nextReceipt', label: 'RECEIPT_NEXT', shortcut: this.cfKeys.newRecord, enabled: computed(() => this.mayReceive && calm()),
        run: () => { void this.router.navigate(['/udhaar/receipt/new']); } },
      { id: 'account', label: 'ACCOUNT_TITLE', shortcut: this.keys.account, enabled: computed(() => !!this.receipt() && calm()),
        run: () => { void this.router.navigate(['/udhaar/account', this.receipt()!.partyId]); } },
      { id: 'correct', label: 'RECEIPT_CORRECT', shortcut: this.keys.correct, enabled: this.canCorrect, run: () => this.startCorrection() },
      { id: 'sendCorrection', label: 'RECEIPT_CORRECT', shortcut: this.keys.send, enabled: computed(() => this.correcting() && !this.busy()),
        run: () => this.correct() },
      { id: 'cancelCorrection', label: 'BILL_BACK', shortcut: this.cfKeys.cancel,
        enabled: computed(() => this.correcting() && !this.busy() && !this.lost()), run: () => this.correcting.set(false) },
    ], { destroyRef });
    // The browser's own print menu gives one line, never the receipt: that print would not be counted (styles.scss).
    const body = inject(DOCUMENT).body;
    body.classList.add('cf-bill-screen');
    effect(() => body.style.setProperty('--cf-print-fallback', JSON.stringify(this.text('RECEIPT_PRINT_USE_BUTTON'))));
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
    this.correcting.set(false);
    this.receiptKey = newUuid();
    // Navigation state of the entry screen: the key was used before for another receipt, and this is that one.
    this.notice.set((history.state as { receiptDifferent?: unknown } | null)?.receiptDifferent === true ? this.text('RECEIPT_DIFFERENT') : null);
    try {
      const receipt = await this.api.receipt(id);
      if (mine === this.request) this.receipt.set(receipt);
    } catch (error) {
      if (mine !== this.request) return;
      this.receipt.set(null);
      this.error.set(this.failureText(error));
    }
  }

  async print(): Promise<void> {
    const receipt = this.receipt();
    if (!receipt || this.printing()) return;
    const mine = this.request; // another receipt, or another page, makes it move
    this.printing.set(true);
    this.error.set(null);
    try {
      const print = await this.api.print(receipt.id);
      if (mine !== this.request) return; // never a dialog over another receipt; the copy stays counted
      this.receipt.set(print.receipt); // as it is now: it may have been taken back meanwhile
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

  private startCorrection(): void {
    this.note.set({});
    this.noteMessages.set([]);
    this.error.set(null);
    this.correcting.set(true);
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private async correct(): Promise<void> {
    const form = this.form();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    const id = this.receipt()!.id;
    this.busy.set(true);
    this.error.set(null);
    this.noteMessages.set([]);
    try {
      const answer = await this.api.correct(id, { receiptKey: this.receiptKey, note: String(this.note()['note']).trim() });
      this.lost.set(false);
      await this.router.navigate(['/udhaar/receipts', answer.receipt.id], { state: { receiptDifferent: answer.different } });
    } catch (error) {
      const failure = failureOf(error);
      // After a lost answer a 401 or 429 says nothing about the first try: it may be stored, so the form stays locked.
      const unknown = failure.unknown || (this.lost() && [401, 429].includes(failure.status));
      this.lost.set(unknown);
      if (unknown) return void this.error.set(serverErrorText(failure) ?? this.text('RECEIPT_CORRECT_UNKNOWN', { key: this.keys.send }));
      const inline = failure.messages.filter((m) => m.field === 'note');
      this.noteMessages.set(inline.map((m) => ({ code: m.code, text: m.text, field: 'note', displayType: 'INLINE' })));
      if (failure.messages.some((m) => m.code === 'RECEIPT_ALREADY_CORRECTED')) await this.load(id);
      const rest = failure.messages.filter((m) => !inline.includes(m)).map((m) => m.text).join(' ');
      if (rest) this.error.set(rest);
    } finally {
      this.busy.set(false);
    }
  }

  private readonly text = (code: string, params?: Record<string, unknown>): string => this.messages.resolve(code, params).text;

  private readonly english = (code: string, params?: Record<string, unknown>): string => this.messages.resolveEnglish(code, params);

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('BILL_NO_ANSWER'));
  }
}
