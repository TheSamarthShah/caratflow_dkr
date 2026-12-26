import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, Decimal, FieldMessage } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { Account, PayBackRequest, ReceiptAnswer, ReceiptRequest, UdhaarApi } from '../udhaar-api';
import { OPEN_BILLS, RECEIPT_LAYOUT, receiptForm } from '../udhaar.defs';
import { balanceText, dec, divideOldestFirst, docText, money } from '../udhaar-text';

type Row = Record<string, unknown>;
/** What was sent; the same body goes again after a lost answer, so nothing is ever written twice. */
type Sent = { kind: 'receive'; body: ReceiptRequest } | { kind: 'payBack'; body: PayBackRequest };

/** F9 asks and F9 again saves, as on the bill. Alt+O divides the money again: oldest bill first. */
export const RECEIPT_KEYS = { save: 'F9', oldest: 'Alt+O', retry: 'Alt+R' };

/**
 * Money from a customer (D24), and with `payBack` a customer's credit paid back. The money is divided over the open bills,
 * oldest first, until the counter changes a part by hand; what no bill gets is on account, and what is more than owed stays
 * as the customer's credit (said in the confirm panel, never silently).
 *
 * Division and "after this receipt" are exact Decimal sums for the eye; the server works everything out again, and refuses
 * when what was due has moved since this screen read it.
 */
@Component({
  selector: 'app-receipt-entry',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './receipt-entry.html',
  styleUrl: './receipt-entry.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)' },
})
export class ReceiptEntry {
  /** Route data: this screen pays credit back. */
  readonly payBack = input<boolean>();
  /** `?party=42`: opened from that customer's account. */
  readonly party = input<string>();

  private readonly api = inject(UdhaarApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly confirm = inject(CfConfirm);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = RECEIPT_KEYS;

  /** What F9 does here, on the button and in the status bar. */
  readonly saveLabel = computed(() => (this.payBack() ? 'PAY_BACK_SAVE' : 'RECEIPT_SAVE'));
  readonly entity = computed(() => receiptForm(!!this.payBack()));
  readonly layout = RECEIPT_LAYOUT;
  readonly def = OPEN_BILLS;

  readonly initial = signal<Row>({});
  readonly value = signal<Row>({});
  readonly formMessages = signal<readonly FieldMessage[]>([]);
  readonly account = signal<Account | null>(null);
  readonly rows = signal<readonly Row[]>([]);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly prompt = signal<{ title: string; lines: string[]; credit: string | null } | null>(null);
  /** Sent, and nobody knows whether it was saved. Everything is locked until Alt+R has an answer. */
  readonly lost = signal<Sent | null>(null);
  readonly locked = computed(() => this.busy() || !!this.lost() || !!this.prompt());

  private receiptKey = newUuid();
  private accountRequest = 0;
  private ownNavigation = false;
  private closePrompt: (() => void) | null = null;
  private readonly form = viewChild.required<CfForm>('form');
  private readonly grid = viewChild<CfGrid>('grid');
  private readonly promptPanel = viewChild<ElementRef<HTMLElement>>('promptPanel');

  private readonly amount = computed(() => dec(this.value()['amount']));
  /** The parts as this screen wrote them (row id → amount): any other value means the counter divides by hand. */
  private readonly divided = signal<ReadonlyMap<unknown, number | null>>(new Map());

  /** How the money falls: on named bills, on account, and more than owed. */
  readonly split = computed(() => {
    const account = this.account();
    if (!account || this.payBack()) return null;
    const amount = this.amount();
    const named = (this.grid()?.rows() ?? []).reduce((sum, r) => sum.plus(dec(r['pay'])), Decimal.ZERO);
    const owes = dec(account.balance).compare(Decimal.ZERO) > 0 ? dec(account.balance) : Decimal.ZERO;
    const extra = amount.minus(owes);
    const credit = extra.compare(Decimal.ZERO) > 0 ? extra : Decimal.ZERO;
    return { named, credit, onAccount: amount.minus(named).minus(credit), after: dec(account.balance).minus(amount) };
  });
  readonly view = computed(() => {
    const account = this.account();
    if (!account) return null;
    const s = this.split();
    const some = !this.amount().isZero();
    return {
      now: balanceText(dec(account.balance), this.text),
      after: some ? balanceText(dec(account.balance)[this.payBack() ? 'plus' : 'minus'](this.amount()), this.text) : null,
      onAccount: s && s.onAccount.compare(Decimal.ZERO) > 0 ? money(s.onAccount.toNumber()) : null,
      credit: s && !s.credit.isZero() ? money(s.credit.toNumber()) : null,
    };
  });

  readonly statusKeys = computed(() => keyHints(this.registry.actions(),
    this.prompt() ? ['confirmReceipt', 'cancelReceipt'] : ['retry', 'saveReceipt', 'oldestFirst', 'nextPart']));

  constructor() {
    const destroyRef = inject(DestroyRef);
    const free = computed(() => !this.locked());
    const label = this.saveLabel;
    this.registry.register([
      // A getter: the route sets `payBack` only after this constructor.
      { id: 'saveReceipt', get label() { return label(); }, shortcut: this.keys.save, enabled: free, run: () => this.ask() },
      { id: 'oldestFirst', label: 'RECEIPT_OLDEST_FIRST', shortcut: this.keys.oldest, enabled: computed(() => free() && this.rows().length > 0),
        run: () => this.divide() },
      { id: 'retry', label: 'BILL_RETRY', shortcut: this.keys.retry, enabled: computed(() => !this.busy() && !!this.lost()), run: () => this.retry() },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', shortcut: this.cfKeys.nextPart, enabled: free, run: () => this.otherPart() },
      { id: 'prevPart', label: 'ACTION_PREV_PART', shortcut: this.cfKeys.prevPart, enabled: free, run: () => this.otherPart() },
    ], { destroyRef });
    destroyRef.onDestroy(() => {
      this.accountRequest++;
      this.closePrompt?.();
    });

    effect(() => {
      const party = Number(this.party());
      untracked(() => { if (party) void this.open(party); });
    });
    const picked = computed(() => (typeof this.value()['partyId'] === 'number' ? (this.value()['partyId'] as number) : null));
    effect(() => {
      const partyId = picked();
      untracked(() => { if (partyId !== (this.account()?.partyId ?? null)) void this.read(partyId); });
    });
    // A new amount is divided again, unless the counter has changed a part by hand: then Alt+O does it.
    effect(() => {
      this.amount();
      untracked(() => { if (!this.byHand()) this.divide(); });
    });
    if (!this.party()) afterNextRender(() => this.form().focusFirst());
  }

  /** Opened from an account: the customer is filled in and the cursor waits at the amount. */
  private async open(partyId: number): Promise<void> {
    if (!(await this.read(partyId))) return;
    const a = this.account()!;
    this.initial.set({ partyId, partyName: a.name, phone: a.phone });
    afterNextRender(() => this.form().focusField('amount'), { injector: this.injector });
  }

  private async read(partyId: number | null): Promise<boolean> {
    const mine = ++this.accountRequest;
    this.error.set(null);
    if (partyId === null) {
      this.show(null);
      return false;
    }
    try {
      const account = await this.api.account(partyId);
      if (mine !== this.accountRequest) return false;
      this.show(account);
      return true;
    } catch (error) {
      if (mine !== this.accountRequest) return false;
      this.show(null);
      this.error.set(this.failureText(error));
      return false;
    }
  }

  private show(account: Account | null): void {
    this.account.set(account);
    this.divided.set(new Map());
    this.rows.set(this.payBack() ? [] : (account?.open ?? []).map((d) => ({ ...d, doc: docText(d, this.text), pay: null })));
    afterNextRender(() => this.divide(), { injector: this.injector }); // the grid holds the new rows only then
  }

  private byHand(): boolean {
    const written = this.divided();
    return (this.grid()?.rows() ?? []).some((r) => (r['pay'] ?? null) !== (written.get(r['id']) ?? null));
  }

  /** The amount over the open bills, oldest first. */
  private divide(): void {
    const grid = this.grid();
    if (!grid) return;
    const rows = grid.rows();
    const parts = divideOldestFirst(this.amount(), rows.map((r) => r['due'])).map((p) => (p.isZero() ? null : p.toNumber()));
    this.divided.set(new Map(rows.map((r, i) => [r['id'], parts[i]])));
    rows.forEach((r, i) => { if ((r['pay'] ?? null) !== parts[i]) grid.setCell(grid.keyOf(r)!, 'pay', parts[i], 'system'); });
  }

  private otherPart(): void {
    const inGrid = !!document.activeElement?.closest('[data-cf-part="openBills"]');
    if (inGrid || !this.grid()?.focusFirst()) this.form().focusFirst();
  }

  /** Enter past the last field: the open bills, if there are any, else F9 waits. */
  formDone(): void {
    if (!this.rows().length || !this.grid()?.focusFirst()) void this.registry.run('saveReceipt');
  }

  /** First F9: what will be written, in words. Nothing is saved yet. */
  private async ask(): Promise<void> {
    this.error.set(null);
    this.formMessages.set([]);
    const form = this.form();
    if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
    if (this.grid() && !this.grid()!.submit()) return void this.grid()!.focusFirstError();
    const account = this.account();
    if (!account || account.partyId !== this.value()['partyId']) return; // still being read, or it failed and says so
    const amount = this.amount();
    if (amount.isZero()) {
      this.formMessages.set([{ code: 'RECEIPT_NO_AMOUNT', text: this.text('RECEIPT_NO_AMOUNT'), field: 'amount', displayType: 'INLINE' }]);
      return void form.focusField('amount');
    }
    const problem = this.payBack() ? this.payBackProblem(account, amount) : this.splitProblem(amount);
    if (problem) return this.error.set(problem);

    const v = this.view()!;
    this.prompt.set({
      title: this.text(this.payBack() ? 'PAY_BACK_ASK' : 'RECEIPT_ASK', {
        amount: money(amount.toNumber()), mode: this.text(`PAY_MODE_${this.value()['mode']}`), customer: account.name,
      }),
      lines: [
        ...this.named().map((r) => `${r['doc']}: ₹${money(r['pay'])}`),
        ...(v.onAccount ? [this.text('RECEIPT_ON_ACCOUNT', { amount: v.onAccount })] : []),
        this.text('RECEIPT_AFTER', { balance: v.after }),
      ],
      credit: v.credit && this.text('RECEIPT_CREDIT', { amount: v.credit }),
    });
    // As on the bill: a modal scope, so only a fresh F9 saves and only Esc goes back. Enter (a scanner) does nothing.
    const unregister = this.registry.register([
      { id: 'confirmReceipt', label: this.saveLabel(), enabled: signal(true), shortcut: this.keys.save, releaseFirst: true, run: () => { void this.save(); } },
      { id: 'cancelReceipt', label: 'BILL_BACK', enabled: signal(true), shortcut: this.cfKeys.cancel, run: () => this.cancel() },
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

  private splitProblem(amount: Decimal): string | null {
    const over = this.named().find((r) => dec(r['pay']).compare(dec(r['due'])) > 0);
    if (over) return this.text('RECEIPT_PART_OVER_DUE', { bill: over['doc'], due: money(over['due']) });
    const named = this.split()!.named;
    return named.compare(amount) > 0 ? this.text('RECEIPT_PARTS_TOO_MUCH', { named: money(named.toNumber()), amount: money(amount.toNumber()) }) : null;
  }

  private payBackProblem(account: Account, amount: Decimal): string | null {
    const credit = Decimal.ZERO.minus(dec(account.balance));
    return credit.compare(amount) >= 0 ? null
      : this.text('PAY_BACK_ONLY_CREDIT', { credit: money(credit.compare(Decimal.ZERO) > 0 ? credit.toNumber() : 0) });
  }

  private cancel(): void {
    this.closePrompt?.();
    afterNextRender(() => this.form().focusField('amount'), { injector: this.injector });
  }

  /** Second F9. */
  private async save(): Promise<void> {
    if (!this.closePrompt) return;
    const credit = !!this.prompt()!.credit;
    this.closePrompt();
    const v = this.value();
    const line = (name: string) => (typeof v[name] === 'string' && (v[name] as string).trim() ? (v[name] as string).trim() : null);
    const body: PayBackRequest = {
      receiptKey: this.receiptKey, partyId: v['partyId'] as number, mode: String(v['mode']), amount: this.amount().toString(2),
      reference: line('reference'), note: line('note'),
    };
    await this.send(this.payBack() ? { kind: 'payBack', body } : {
      kind: 'receive',
      body: {
        ...body, keepAsCredit: credit,
        bills: this.named().map((r) => ({ entryId: r['id'] as number, amount: dec(r['pay']).toString(2), due: dec(r['due']).toString(2) })),
      },
    });
  }

  private retry(): Promise<void> {
    return this.send(this.lost()!);
  }

  private async send(sent: Sent): Promise<void> {
    const doubt = !!this.lost();
    this.busy.set(true);
    this.error.set(null);
    try {
      const answer = await (sent.kind === 'receive' ? this.api.receive(sent.body) : this.api.payBack(sent.body));
      this.lost.set(null);
      await this.saved(answer);
    } catch (error) {
      const failure = failureOf(error);
      // Signed out or throttled says nothing about an earlier try: still not known.
      if (failure.unknown || (doubt && [401, 429].includes(failure.status))) {
        this.lost.set(sent);
        this.error.set(serverErrorText(failure));
        return;
      }
      this.lost.set(null);
      const inline = failure.messages.filter((m) => m.field && this.entity().fields.some((f) => f.name === m.field));
      this.formMessages.set(inline.map((m) => ({ code: m.code, text: m.text, field: m.field!, displayType: 'INLINE' })));
      const rest = failure.messages.filter((m) => !inline.includes(m)).map((m) => m.text).join(' ');
      // The account moved since it was read (another counter took money): the new amounts, then the reason.
      if (failure.messages.some((m) => ['RECEIPT_DUE_CHANGED', 'RECEIPT_MORE_THAN_OWED', 'PAY_BACK_TOO_MUCH'].includes(m.code))) {
        await this.read(this.account()?.partyId ?? null);
      }
      if (rest || !inline.length) this.error.set(rest || this.text('BILL_NO_ANSWER'));
      if (inline.length) afterNextRender(() => this.form().focusFirstError(), { injector: this.injector });
    } finally {
      this.busy.set(false);
    }
  }

  /** The stored receipt, ready to print. A key used before with other content shows what IS stored, and says so there. */
  private async saved(answer: ReceiptAnswer): Promise<void> {
    this.ownNavigation = true;
    const shown = await this.router.navigate(['/udhaar/receipts', answer.receipt.id],
      { replaceUrl: true, state: { receiptDifferent: answer.different } }).catch(() => false);
    this.ownNavigation = false;
    if (shown) return;
    // Its page did not load: say it is saved, or it is written a second time.
    this.receiptKey = newUuid();
    this.initial.set({});
    this.show(null);
    this.error.set(this.text('RECEIPT_SAVED_NO', { no: answer.receipt.receiptNo }));
  }

  hasUnsavedChanges(): boolean {
    return !this.ownNavigation && (this.busy() || !!this.lost() || !this.amount().isZero());
  }

  async mayLeave(): Promise<boolean> {
    if (!this.hasUnsavedChanges()) return true;
    if (!this.busy() && !this.lost()) return this.confirm.discardChanges();
    return this.confirm.ask({ title: 'RECEIPT_LEAVE_TITLE', message: 'RECEIPT_LEAVE_UNKNOWN', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
  }

  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedChanges()) event.preventDefault();
  }

  private readonly text = (code: string, params?: Record<string, unknown>): string => this.messages.resolve(code, params).text;

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('BILL_NO_ANSWER'));
  }
}
