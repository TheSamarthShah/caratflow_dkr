import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, Decimal, FieldMessage, RowKey } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { OneWrite } from '../../../core/data/one-write';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { dec, divideOldestFirst, money } from '../../udhaar/udhaar-text';
import { PurchaseApi, SupplierAccount, SupplierPaymentAnswer, SupplierPaymentRequest } from '../purchase-api';
import { OPEN_DEBTS, PAY_FORM, PAY_LAYOUT } from '../purchase.defs';
import { debtText, supplierBalance } from '../supplier-text';

type Row = Record<string, unknown>;
export const PAY_KEYS = { save: 'F9', oldest: 'Alt+O', retry: 'Alt+R', account: 'Alt+U' };

/**
 * Money to a supplier (D27 step 2), like a customer's receipt the other way round. Space ticks what is paid: the amount is then their sum,
 * unless somebody typed another one. The money is divided over the ticked ones, else over all, by the day they must be paid; a part
 * changed by hand stays.
 *
 * F9 shows what will be written, F9 again saves it. Two things are asked there once more and never refused: paying more than is owed (an
 * advance), and more cash than the day's limit. Both sums go along with the answer; if they moved meanwhile, the server asks again.
 */
@Component({
  selector: 'app-supplier-pay',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './pay.html',
  styleUrl: './pay.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)' },
})
export class SupplierPay {
  /** `?supplier=9`, with `&debt=31` (an account row, from the due list) or `&bill=4` (from a bill): that one is ticked. */
  readonly supplier = input<string>();
  readonly debt = input<string>();
  readonly bill = input<string>();

  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly confirm = inject(CfConfirm);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = PAY_KEYS;
  readonly entity = PAY_FORM;
  readonly layout = PAY_LAYOUT;
  readonly def = OPEN_DEBTS;

  readonly initial = signal<Row>({});
  readonly value = signal<Row>({});
  readonly account = signal<SupplierAccount | null>(null);
  readonly rows = signal<readonly Row[]>([]);
  readonly ticked = signal<readonly RowKey[]>([]);
  readonly problem = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  private readonly checks = signal<readonly FieldMessage[]>([]);
  readonly write = new OneWrite<SupplierPaymentRequest>(PAY_FORM.fields.map((f) => f.name), () => this.text('BILL_NO_ANSWER'));
  readonly formMessages = computed(() => [...this.checks(), ...this.write.inline()]);
  readonly prompt = signal<{ title: string; lines: string[]; warnings: string[] } | null>(null);
  readonly locked = computed(() => this.write.locked() || !!this.prompt());

  private saveKey = newUuid();
  private request = 0;
  private stored = false;
  /** The amount this screen filled in from the ticked rows; another one was typed and stays. */
  private suggested: Decimal | null = null;
  private closePrompt: (() => void) | null = null;
  private readonly form = viewChild.required<CfForm>('form');
  private readonly grid = viewChild<CfGrid>('grid');
  private readonly promptPanel = viewChild<ElementRef<HTMLElement>>('promptPanel');

  private readonly amount = computed(() => dec(this.value()['amount']));
  /** The parts as this screen wrote them (row key → amount): any other value means somebody divides by hand. */
  private readonly divided = signal<ReadonlyMap<unknown, number | null>>(new Map());

  /** How the money falls: on named debts, on account, and more than owed. */
  readonly split = computed(() => {
    const account = this.account();
    if (!account) return null;
    const amount = this.amount();
    const named = (this.grid()?.rows() ?? []).reduce((sum, r) => sum.plus(dec(r['pay'])), Decimal.ZERO);
    const balance = dec(account.balance);
    const extra = amount.minus(balance.compare(Decimal.ZERO) > 0 ? balance : Decimal.ZERO);
    const advance = extra.compare(Decimal.ZERO) > 0 ? extra : Decimal.ZERO;
    const cash = this.value()['mode'] === 'CASH' ? dec(account.cashToday).plus(amount) : Decimal.ZERO;
    return {
      named, advance, onAccount: amount.minus(named).minus(advance), after: balance.minus(amount),
      cashTotal: cash.compare(dec(account.cashLimit)) > 0 ? cash : null,
    };
  });
  readonly view = computed(() => {
    const [a, s] = [this.account(), this.split()];
    if (!a || !s) return null;
    const some = !this.amount().isZero();
    return {
      now: supplierBalance(a.balance, this.text), after: some ? supplierBalance(s.after.toNumber(), this.text) : null,
      onAccount: some && s.onAccount.compare(Decimal.ZERO) > 0 ? money(s.onAccount.toNumber()) : null,
      advance: some && !s.advance.isZero() ? money(s.advance.toNumber()) : null,
      cash: some && s.cashTotal ? { total: money(s.cashTotal.toNumber()), limit: money(a.cashLimit) } : null,
      inactive: !a.isActive,
    };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(),
    this.prompt() ? ['confirmPayment', 'cancelPayment'] : ['retry', 'savePayment', 'dueFirst', 'account', 'nextPart']));

  constructor() {
    const destroyRef = inject(DestroyRef);
    const free = computed(() => !this.locked());
    this.registry.register([
      { id: 'savePayment', label: 'SUPPLIER_PAY_SAVE', shortcut: this.keys.save, enabled: computed(() => free() && this.account()?.isActive !== false), run: () => this.ask() },
      { id: 'dueFirst', label: 'SUPPLIER_DUE_FIRST', shortcut: this.keys.oldest, enabled: computed(() => free() && this.rows().length > 0), run: () => this.divide() },
      {
        id: 'retry', label: 'BILL_RETRY', shortcut: this.keys.retry, enabled: computed(() => !this.write.busy() && !!this.write.lost()),
        run: () => this.send(this.write.lost()!),
      },
      {
        id: 'account', label: 'SUPPLIER_ACCOUNT_TITLE', shortcut: this.keys.account, enabled: computed(() => free() && !!this.account()),
        run: () => { void this.router.navigate(['/purchases/accounts', this.account()!.supplierId]); },
      },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', shortcut: this.cfKeys.nextPart, enabled: free, run: () => this.otherPart() },
      { id: 'prevPart', label: 'ACTION_PREV_PART', shortcut: this.cfKeys.prevPart, enabled: free, run: () => this.otherPart() },
    ], { destroyRef });
    destroyRef.onDestroy(() => {
      this.request++;
      this.closePrompt?.();
    });

    effect(() => {
      const supplier = Number(this.supplier());
      untracked(() => { if (supplier) void this.open(supplier); });
    });
    const picked = computed(() => (typeof this.value()['supplierId'] === 'number' ? (this.value()['supplierId'] as number) : null));
    effect(() => {
      const supplierId = picked();
      untracked(() => { if (supplierId !== (this.account()?.supplierId ?? null)) void this.read(supplierId); });
    });
    effect(() => {
      this.ticked();
      untracked(() => this.onTicked());
    });
    // Another amount is divided again, unless a part was changed by hand: then Alt+O does it.
    effect(() => {
      this.amount();
      untracked(() => { if (this.account() && !this.byHand()) this.divide(); });
    });
    if (!this.supplier()) afterNextRender(() => this.form().focusFirst());
  }

  /** Opened from an account, the due list or a bill: supplier filled in, what is chosen ticked, the cursor at the amount. */
  private async open(supplierId: number): Promise<void> {
    if (!(await this.read(supplierId))) return;
    const a = this.account()!;
    const chosen = a.open.find((d) => String(d.entryId) === this.debt() || (d.billId !== null && String(d.billId) === this.bill()));
    if (chosen) this.suggested = dec(chosen.due);
    else if (this.debt() || this.bill()) this.notice.set(this.text('SUPPLIER_ALREADY_PAID'));
    this.initial.set({ supplierId, supplierName: a.name, amount: chosen?.due ?? null });
    if (chosen) this.ticked.set([chosen.entryId]);
    afterNextRender(() => this.form().focusField('amount'), { injector: this.injector });
  }

  private async read(supplierId: number | null): Promise<boolean> {
    const mine = ++this.request;
    this.problem.set(null);
    this.notice.set(null);
    if (supplierId === null) {
      this.show(null);
      return false;
    }
    try {
      const account = await this.api.account(supplierId);
      if (mine !== this.request) return false;
      this.show(account);
      return true;
    } catch (error) {
      if (mine !== this.request) return false;
      this.show(null);
      const failure = failureOf(error);
      this.problem.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('BILL_NO_ANSWER')));
      return false;
    }
  }

  private show(account: SupplierAccount | null): void {
    const before = this.account();
    this.account.set(account);
    // Read again after a refusal and nothing moved: parts typed by hand stay.
    if (account && before?.supplierId === account.supplierId && JSON.stringify(before.open) === JSON.stringify(account.open)) return;
    this.divided.set(new Map());
    this.rows.set((account?.open ?? []).map((d) => ({ ...d, doc: debtText(d, this.text), pay: null })));
    const open = new Set<RowKey>(account?.open.map((d) => d.entryId));
    if (this.ticked().some((k) => !open.has(k))) this.ticked.update((keys) => keys.filter((k) => open.has(k)));
    afterNextRender(() => this.divide(), { injector: this.injector }); // the grid holds the new rows only then
  }

  /** The ticked rows' sum is the amount, but a typed amount is never overwritten. */
  private onTicked(): void {
    if (!this.account()) return; // also the first run, before the grid has its rows
    const keys = new Set(this.ticked());
    const sum = (this.account()?.open ?? []).filter((d) => keys.has(d.entryId)).reduce((s, d) => s.plus(dec(d.due)), Decimal.ZERO);
    const now = this.amount();
    if (now.compare(sum) !== 0 && (now.isZero() || (this.suggested && now.compare(this.suggested) === 0))) {
      this.suggested = sum;
      this.form().set({ amount: sum.isZero() ? null : sum.toNumber() });
    }
    this.divide();
  }

  private byHand(): boolean {
    const written = this.divided();
    return (this.grid()?.rows() ?? []).some((r) => (r['pay'] ?? null) !== (written.get(r['entryId']) ?? null));
  }

  /** The amount over the ticked debts, else over all: what must be paid first comes first, as the server sends them. */
  private divide(): void {
    const grid = this.grid();
    if (!grid) return;
    const rows = grid.rows();
    const ticked = new Set(this.ticked());
    const dues = rows.map((r) => (!ticked.size || ticked.has(r['entryId'] as number) ? r['due'] : 0));
    const parts = divideOldestFirst(this.amount(), dues).map((p) => (p.isZero() ? null : p.toNumber()));
    this.divided.set(new Map(rows.map((r, i) => [r['entryId'], parts[i]])));
    rows.forEach((r, i) => { if ((r['pay'] ?? null) !== parts[i]) grid.setCell(grid.keyOf(r)!, 'pay', parts[i], 'system'); });
  }

  private otherPart(): void {
    const inGrid = !!document.activeElement?.closest('[data-cf-part="openDebts"]');
    if (inGrid || !this.grid()?.focusFirst()) this.form().focusFirst();
  }

  /** Enter past the last field: the open debts, if there are any, else F9's question. */
  formDone(): void {
    if (!this.rows().length || !this.grid()?.focusFirst()) void this.registry.run('savePayment');
  }

  /** First F9: what will be written, in words. Nothing is saved yet. */
  private async ask(): Promise<void> {
    this.write.error.set(null);
    this.write.inline.set([]);
    this.checks.set([]);
    this.problem.set(null);
    const [form, grid] = [this.form(), this.grid()];
    if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
    if (grid && (!(await grid.flush()) || !grid.submit())) return void grid.focusFirstError();
    const [account, value] = [this.account(), this.value()];
    if (!account || account.supplierId !== value['supplierId']) return; // still being read, or it failed and says so
    if (!this.byHand()) this.divide(); // an amount typed right before F9 without Enter
    const amount = this.amount();
    if (amount.isZero()) {
      this.checks.set([{ code: 'RECEIPT_NO_AMOUNT', text: this.text('RECEIPT_NO_AMOUNT'), field: 'amount', displayType: 'INLINE' }]);
      return void form.focusField('amount');
    }
    const over = this.named().find((r) => dec(r['pay']).compare(dec(r['due'])) > 0);
    if (over) return this.problem.set(this.text('RECEIPT_PART_OVER_DUE', { bill: over['doc'], due: money(over['due']) }));
    const { named } = this.split()!;
    if (named.compare(amount) > 0) {
      return this.problem.set(this.text('SUPPLIER_PARTS_MORE', { named: money(named.toNumber()), amount: money(amount.toNumber()) }));
    }

    const v = this.view()!;
    this.prompt.set({
      title: this.text('SUPPLIER_PAY_ASK', { amount: money(amount.toNumber()), mode: this.text(`PAY_MODE_${value['mode']}`), supplier: account.name }),
      lines: [
        ...(value['mode'] === 'CHEQUE' ? [this.text('SUPPLIER_CHEQUE_DATED', { day: formatDateOnly(value['chequeDate'] as string) })] : []),
        ...this.named().map((r) => `${[r['doc'], r['supplierBillNo']].filter(Boolean).join(' · ')}: ₹${money(r['pay'])}`),
        ...(v.onAccount ? [this.text('SUPPLIER_ON_ACCOUNT', { amount: v.onAccount })] : []),
        this.text('SUPPLIER_AFTER', { balance: v.after }),
      ],
      warnings: [...(v.advance ? [this.text('SUPPLIER_ADVANCE_ASK', { amount: v.advance })] : []), ...(v.cash ? [this.text('SUPPLIER_CASH_ASK', v.cash)] : [])],
    });
    // A modal scope: only a FRESH F9 saves (releaseFirst: a held key never does) and only Esc goes back. Enter does nothing.
    const unregister = this.registry.register([
      { id: 'confirmPayment', label: 'SUPPLIER_PAY_SAVE', enabled: signal(true), shortcut: this.keys.save, releaseFirst: true, run: () => { void this.save(); } },
      { id: 'cancelPayment', label: 'BILL_BACK', enabled: signal(true), shortcut: this.cfKeys.cancel, run: () => this.cancel() },
    ], { modal: true });
    this.closePrompt = () => {
      unregister();
      this.closePrompt = null;
      this.prompt.set(null);
    };
    afterNextRender(() => this.promptPanel()?.nativeElement.focus(), { injector: this.injector });
  }

  private named(): Row[] {
    return (this.grid()?.rows() ?? []).filter((r) => !dec(r['pay']).isZero()) as Row[];
  }

  private cancel(): void {
    this.closePrompt?.();
    afterNextRender(() => this.form().focusField('amount'), { injector: this.injector });
  }

  /** Second F9. */
  private async save(): Promise<void> {
    if (!this.closePrompt) return;
    const { advance, cashTotal } = this.split()!; // what the panel has just shown
    this.closePrompt();
    const v = this.value();
    const line = (name: string) => (typeof v[name] === 'string' && (v[name] as string).trim() ? (v[name] as string).trim() : null);
    await this.send({
      saveKey: this.saveKey, supplierId: v['supplierId'] as number, mode: String(v['mode']), amount: this.amount().toString(2),
      reference: line('reference'), chequeDate: v['mode'] === 'CHEQUE' ? line('chequeDate') : null, note: line('note'),
      bills: this.named().map((r) => ({ entryId: r['entryId'] as number, amount: dec(r['pay']).toString(2), due: dec(r['due']).toString(2) })),
      advance: advance.isZero() ? null : advance.toString(2), cashDayTotal: cashTotal?.toString(2) ?? null,
    });
  }

  private async send(body: SupplierPaymentRequest): Promise<void> {
    let answer: SupplierPaymentAnswer | null = null;
    if (await this.write.run(body, (b) => this.api.pay(b), (a) => { answer = a; })) return this.saved(answer!);
    if (this.write.lost()) return;
    // Refused: somebody else may have paid meanwhile. The account as it is now, so the next F9 asks with the right sums.
    await this.read(this.account()?.supplierId ?? null);
    if (this.write.inline().length) afterNextRender(() => this.form().focusFirstError(), { injector: this.injector });
  }

  /** The stored payment, ready to print. A key used before with other content shows what IS stored, and says so there. */
  private async saved(answer: SupplierPaymentAnswer): Promise<void> {
    this.stored = true;
    const shown = await this.router.navigate(['/purchases/payments', answer.payment.id],
      { replaceUrl: true, state: { paymentDifferent: answer.different } }).catch(() => false);
    if (shown) return;
    // Its page did not load: say it is saved, or it is written a second time.
    this.stored = false;
    this.saveKey = newUuid();
    this.suggested = null;
    this.ticked.set([]);
    this.initial.set({});
    this.show(null);
    this.problem.set(this.text('SUPPLIER_PAYMENT_SAVED_NO', { no: answer.payment.paymentNo }));
  }

  hasUnsavedChanges(): boolean {
    return !this.stored && (this.write.locked() || this.form().dirty());
  }

  async mayLeave(): Promise<boolean> {
    if (!this.hasUnsavedChanges()) return true;
    if (!this.write.locked()) return this.confirm.discardChanges();
    return this.confirm.ask({ title: 'SUPPLIER_PAY_UNKNOWN_TITLE', message: 'SUPPLIER_PAY_LEAVE_UNKNOWN', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
  }

  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedChanges()) event.preventDefault();
  }

  private readonly text = (code: string, params?: Record<string, unknown>): string => this.messages.resolve(code, params).text;
}
