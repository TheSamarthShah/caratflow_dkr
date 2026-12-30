import { DOCUMENT } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, formatNumber } from '@cf/ui/core';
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
import { dec, money } from '../../udhaar/udhaar-text';
import { CreditNoteRequest, PurchaseApi, SupplierReturn, SupplierReturnAnswer } from '../purchase-api';
import { PURCHASE_REASON, PURCHASE_REASON_LAYOUT } from '../purchase.defs';
import { CREDIT_NOTE, CREDIT_NOTE_LAYOUT } from '../return.defs';

type Row = Record<string, unknown>;
/** What the open form writes; the same body goes again after a lost answer. */
type Change =
  | { kind: 'takeBack'; body: { saveKey: string; note: string } }
  | { kind: 'note'; body: CreditNoteRequest }
  | { kind: 'withdraw'; body: { reason: string } };
export const RETURN_VIEW_KEYS = { print: 'Ctrl+P', takeBack: 'Alt+X', note: 'Alt+C', send: 'F9', account: 'Alt+U', moneyBack: 'Alt+M' };

/**
 * One return as stored (D27 step 3) and its paper (Ctrl+P), in English (D9): "This is not a GST credit note." The supplier signs for the
 * WEIGHED gross weight; the tag's or bill's stands beside it when they differ. Pieces that never arrived are a claim on the same paper, apart
 * from what he signs for. Every print is counted before it opens.
 *
 * The supplier's own credit note is entered here (Alt+C) and never changes our figures. A return is never changed: Alt+X takes the whole
 * of it back.
 */
@Component({
  selector: 'app-supplier-return-view',
  imports: [CfBanner, CfForm, CfStatusBar, MatIcon, MsgEnPipe, MsgPipe],
  templateUrl: './return-view.html',
  styleUrl: './return-view.scss',
})
export class SupplierReturnView {
  /** From the route. */
  readonly id = input.required<string>();

  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = RETURN_VIEW_KEYS;
  readonly mayReturn = inject(SessionService).can(Permission.purchaseReturn);

  readonly doc = signal<SupplierReturn | null>(null);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly printing = signal(false);
  /** The copy on the paper, only while it prints. */
  readonly copy = signal<{ n: number; at: string; by: string } | null>(null);
  readonly open = signal<Change['kind'] | null>(null);
  readonly initial = signal<Row>({});
  readonly typed = signal<Row>({});
  private readonly noteKind = computed(() => (this.doc()?.isConfirmation ? 'CONFIRMATION' : 'NOTE'));
  readonly entity = computed(() => ({ takeBack: CORRECT_FORM, note: CREDIT_NOTE[this.noteKind()], withdraw: PURCHASE_REASON })[this.open() ?? 'takeBack']);
  readonly layout = computed(() => ({ takeBack: CORRECT_LAYOUT, note: CREDIT_NOTE_LAYOUT[this.noteKind()], withdraw: PURCHASE_REASON_LAYOUT })[this.open() ?? 'takeBack']);
  readonly heading = computed(() => ({ takeBack: 'RETURN_TAKE_BACK', note: this.noteTitle(), withdraw: 'CREDIT_NOTE_WITHDRAW' })[this.open() ?? 'takeBack']);
  readonly hint = computed(() => ({
    takeBack: 'RETURN_TAKE_BACK_HINT', note: this.doc()?.isConfirmation ? 'CREDIT_NOTE_CONFIRM_HINT' : 'CREDIT_NOTE_HINT', withdraw: 'CREDIT_NOTE_WITHDRAW_HINT',
  })[this.open() ?? 'takeBack']);
  /** Without an answer the form stays locked and F9 sends the same again. */
  readonly write = new OneWrite<Change>((field) => this.entity().fields.some((f) => f.name === field), () => this.text('BILL_NO_ANSWER'));

  private readonly valid = computed(() => !!this.doc() && !this.doc()!.correctsId && !this.doc()!.correctedById);
  private readonly calm = computed(() => !this.open() && !this.write.locked() && !this.printing());
  private readonly validNote = computed(() => this.doc()?.creditNotes.find((n) => !n.withdrawnOn) ?? null);
  /** With a valid credit note the return can't be taken back: the note is withdrawn first. */
  readonly canTakeBack = computed(() => this.mayReturn && this.valid() && this.calm() && !this.validNote());
  readonly canNote = computed(() => this.mayReturn && this.valid() && this.calm() && !this.validNote());
  readonly canWithdraw = computed(() => this.mayReturn && this.valid() && this.calm() && !!this.validNote());

  readonly view = computed(() => {
    const d = this.doc();
    if (!d) return null;
    const wt = (v: number) => formatNumber(v, 3);
    const lines = d.lines.map((l) => ({
      no: l.lineNo, missing: l.kind === 'MISSING', tag: l.tagNo, huids: l.huids, what: `${l.categoryName} ${l.purityCode}`, pieces: l.pieces, gross: wt(l.grossWt), net: wt(l.netWt),
      expected: l.weightDiffers && l.expectedGrossWt !== null ? { code: l.tagNo ? 'PRINT_RETURN_TAG_SAYS' : 'PRINT_RETURN_BILL_SAYS', weight: wt(l.expectedGrossWt) } : null,
      bill: l.supplierBillNo ? `${l.supplierBillNo} · ${formatDateOnly(l.supplierBillDate!)}` : null,
      goods: money(l.goodsAmount), gst: money(l.gstAmount), total: money(dec(l.goodsAmount).plus(dec(l.gstAmount)).toNumber()), reason: l.reason,
    }));
    const back = !!d.correctsNo;
    return {
      no: d.returnNo, date: formatDateOnly(d.day), seller: d.seller, name: d.supplierName, gstin: d.supplierGstin, phone: d.supplierPhone, address: d.supplierAddress,
      correctsNo: d.correctsNo, correctedByNo: d.correctedByNo,
      title: back ? 'PRINT_RETURN_BACK' : d.pieces ? 'PRINT_RETURN' : 'PRINT_RETURN_CLAIM',
      sent: lines.filter((l) => !l.missing), missing: lines.filter((l) => l.missing),
      goods: money(d.goodsAmount), gst: money(d.gstAmount), total: money(d.totalAmount), words: amountInWords(moneyText(d.totalAmount)),
      loss: dec(d.loss).isZero() ? null : money(d.loss), note: d.note, by: d.createdBy, at: istTime(d.createdAt),
      // Nobody signs for gold that came back, nor for pieces that were never sent.
      sign: this.valid() && d.pieces ? { pieces: d.pieces, weight: wt(d.grossWt) } : null,
      reasons: lines.filter((l) => l.reason).map((l) => ({ id: l.no, text: `${l.tag ?? l.what}: ${l.reason}` })),
    };
  });
  /** The supplier's papers for this return, withdrawn ones too, beside ours. */
  readonly notes = computed(() => {
    const d = this.doc();
    return (d?.creditNotes ?? []).map((n) => {
      const total = dec(n.taxableAmount).plus(dec(n.gstAmount));
      const more = total.minus(dec(d!.totalAmount));
      const split = dec(n.gstAmount).compare(dec(d!.gstAmount)) !== 0;
      return {
        id: n.id, no: n.noteNo || '–', date: n.noteDate ? formatDateOnly(n.noteDate) : '–', taxable: money(n.taxableAmount), gst: n.isConfirmation ? null : money(n.gstAmount),
        entered: `${formatDateOnly(n.enteredOn)} · ${n.enteredBy}`,
        differs: n.withdrawnOn || (more.isZero() && !split) ? null : this.text('CREDIT_NOTE_DIFFERS', { note: money(total.toNumber()), ours: money(d!.totalAmount), noteGst: money(n.gstAmount), ourGst: money(d!.gstAmount) }),
        alsoOn: n.withdrawnOn || !n.alsoOn ? null : this.text('CREDIT_NOTE_ALSO_ON', { returns: n.alsoOn }),
        withdrawn: n.withdrawnOn ? this.text('CREDIT_NOTE_WITHDRAWN', { day: formatDateOnly(n.withdrawnOn), by: n.withdrawnBy, reason: n.withdrawReason }) : null,
      };
    });
  });
  readonly waits = computed(() => {
    const d = this.doc();
    return d?.waits ? this.text(d.isConfirmation ? 'RETURN_WAITS_CONFIRM' : 'RETURN_WAITS', { days: d.waitingDays }) : null;
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), this.open() ? ['sendChange', 'cancelChange']
    : [...(this.mayReturn ? ['print', 'nextReturn'] : []), 'account', ...(this.canNote() || this.canWithdraw() ? ['note'] : []), ...(this.canTakeBack() ? ['takeBack'] : [])]));

  private saveKey = newUuid();
  private request = 0;
  private readonly paper = viewChild<ElementRef<HTMLElement>>('paper');
  private readonly form = viewChild<CfForm>('form');

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'print', label: 'BILL_PRINT', shortcut: this.keys.print, enabled: computed(() => this.mayReturn && !!this.doc() && this.calm()), run: () => this.print() },
      { id: 'nextReturn', label: 'RETURN_NEXT', shortcut: this.cfKeys.newRecord, enabled: computed(() => this.mayReturn && this.calm()), run: () => { void this.router.navigate(['/purchases/return']); } },
      {
        id: 'account', label: 'SUPPLIER_ACCOUNT_TITLE', shortcut: this.keys.account, enabled: computed(() => !!this.doc() && this.calm()),
        run: () => { void this.router.navigate(['/purchases/accounts', this.doc()!.supplierId]); },
      },
      { id: 'note', label: 'CREDIT_NOTE_TITLE', shortcut: this.keys.note, enabled: computed(() => this.canNote() || this.canWithdraw()), run: () => this.start(this.canNote() ? 'note' : 'withdraw') },
      { id: 'takeBack', label: 'RETURN_TAKE_BACK', shortcut: this.keys.takeBack, enabled: this.canTakeBack, run: () => this.start('takeBack') },
      { id: 'sendChange', label: 'PURCHASE_REASON_SAVE', shortcut: this.keys.send, enabled: computed(() => !!this.open() && !this.write.busy()), run: () => this.send() },
      { id: 'cancelChange', label: 'BILL_BACK', shortcut: this.cfKeys.cancel, enabled: computed(() => !!this.open() && !this.write.locked()), run: () => this.open.set(null) },
    ], { destroyRef });
    // The browser's own print menu gives one line, never the paper: that print would not be counted (styles.scss).
    const body = inject(DOCUMENT).body;
    body.classList.add('cf-bill-screen');
    effect(() => body.style.setProperty('--cf-print-fallback', JSON.stringify(this.text('RETURN_PRINT_USE_BUTTON'))));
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

  private readonly noteTitle = () => (this.doc()?.isConfirmation ? 'CREDIT_NOTE_CONFIRM_TITLE' : 'CREDIT_NOTE_TITLE');
  readonly title = computed(() => this.noteTitle());

  private async load(id: number): Promise<void> {
    const mine = ++this.request;
    this.error.set(null);
    this.open.set(null);
    this.saveKey = newUuid();
    // Navigation state of the return screen: the key was used before for another return, and this is that one.
    this.notice.set((history.state as { returnDifferent?: unknown } | null)?.returnDifferent === true ? this.text('RETURN_DIFFERENT') : null);
    try {
      const doc = await this.api.goodsReturn(id);
      if (mine === this.request) this.doc.set(doc);
    } catch (error) {
      if (mine !== this.request) return;
      this.doc.set(null);
      this.error.set(this.failureText(error));
    }
  }

  async print(): Promise<void> {
    const doc = this.doc();
    if (!doc || this.printing()) return;
    const mine = this.request; // another return, or another page, makes it move
    this.printing.set(true);
    this.error.set(null);
    try {
      const print = await this.api.printReturn(doc.id);
      if (mine !== this.request) return; // never a dialog over another return; the copy stays counted
      this.doc.set(print.return); // as it is now: it may have been taken back meanwhile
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

  private start(kind: Change['kind']): void {
    this.write.error.set(null);
    this.write.inline.set([]);
    this.typed.set({});
    this.initial.set({}); // our figures are never filled in: what is on the supplier's paper is typed, or a difference would go unseen
    this.open.set(kind);
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private async send(): Promise<void> {
    let change = this.write.lost();
    if (!change) {
      const form = this.form()!;
      if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
      const v = this.typed();
      const line = (name: string) => (typeof v[name] === 'string' && (v[name] as string).trim() ? (v[name] as string).trim() : null);
      change = this.open() === 'takeBack' ? { kind: 'takeBack', body: { saveKey: this.saveKey, note: line('note')! } }
        : this.open() === 'withdraw' ? { kind: 'withdraw', body: { reason: line('reason')! } }
          : { kind: 'note', body: { noteNo: line('noteNo'), noteDate: line('noteDate'), taxableAmount: dec(v['taxableAmount']).toString(2), gstAmount: dec(v['gstAmount']).toString(2) } };
    }
    const id = this.doc()!.id;
    let undone: SupplierReturnAnswer | null = null;
    let changed: SupplierReturn | null = null;
    const stored = await this.write.run(change, async (c) => {
      if (c.kind === 'takeBack') undone = await this.api.takeReturnBack(id, c.body);
      else changed = c.kind === 'note' ? await this.api.enterCreditNote(id, c.body) : await this.api.withdrawCreditNote(id, c.body.reason);
    }, () => undefined);
    if (stored) {
      this.open.set(null);
      if (undone) {
        const { return: doc, different } = undone as SupplierReturnAnswer;
        return void this.router.navigate(['/purchases/returns', doc.id], { state: { returnDifferent: different } });
      }
      this.doc.set(changed);
      return;
    }
    if (this.write.lost() || this.write.inline().length) return;
    // Refused, most likely because somebody else did it already: show it as it is now, with the reason.
    const reason = this.write.error();
    await this.load(id);
    this.error.set(reason);
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('BILL_NO_ANSWER'));
  }
}
