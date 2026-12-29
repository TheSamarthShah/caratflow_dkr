import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, Decimal, FieldMessage } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { MessageService } from '../../../core/services/message.service';
import { MsgEnPipe } from '../../../shared/pipes/msg-en.pipe';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { printNode } from '../../../shared/print-node';
import { Account, AccountLine, UdhaarApi } from '../udhaar-api';
import { ACCOUNT_CUSTOMER, ACCOUNT_CUSTOMER_LAYOUT, ACCOUNT_LINES, CORRECT_FORM, CORRECT_LAYOUT, OPENING_FORM, OPENING_LAYOUT } from '../udhaar.defs';
import { balanceText, dec, docText, money } from '../udhaar-text';

type Row = Record<string, unknown>;
/** A text by its code: in the screen's language, or in English for the paper. */
type Resolve = (code: string, params?: Record<string, unknown>) => string;

/** Not Alt+M and Alt+H: they are the app's menu and home. */
export const ACCOUNT_KEYS = { receive: 'Alt+J', payBack: 'Alt+K', opening: 'Alt+O', print: 'Ctrl+P', save: 'F9', reload: 'Alt+R' };

/**
 * One customer's account (D24): every bill, receipt, correction and void of every branch, with the running balance. Enter
 * opens a document of this branch; another branch's can only be read here. Ctrl+P prints the account for the customer.
 *
 * Without an id the page asks for the customer. OWNER and ADMIN also enter here what a customer owed before CaratFlow
 * (Alt+O): one valid opening balance per customer, corrected by its opposite and then entered again.
 */
@Component({
  selector: 'app-account',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MatIcon, MsgEnPipe, MsgPipe],
  templateUrl: './account.html',
  styleUrl: './account.scss',
})
export class AccountPage {
  /** From the route; absent on `/udhaar/account`. */
  readonly id = input<string>();

  private readonly api = inject(UdhaarApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly session = inject(SessionService);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = ACCOUNT_KEYS;
  readonly mayReceive = this.session.can(Permission.udhaarReceive);
  private readonly mayPayBack = this.session.can(Permission.udhaarCorrect);
  private readonly mayOpen = this.session.can(Permission.udhaarOpening);
  readonly shop = this.session.session()?.branchName ?? '';

  readonly customerEntity = ACCOUNT_CUSTOMER;
  readonly customerLayout = ACCOUNT_CUSTOMER_LAYOUT;
  readonly def = ACCOUNT_LINES;
  readonly customerInitial = signal<Row>({});
  readonly customer = signal<Row>({});
  readonly account = signal<Account | null>(null);
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly printing = signal(false);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);

  /** 'enter': a new opening balance; 'correct': taking the valid one back. */
  readonly opening = signal<'enter' | 'correct' | null>(null);
  readonly openingEntity = computed(() => (this.opening() === 'correct' ? CORRECT_FORM : OPENING_FORM));
  readonly openingLayout = computed(() => (this.opening() === 'correct' ? CORRECT_LAYOUT : OPENING_LAYOUT));
  readonly openingValue = signal<Row>({});
  readonly openingMessages = signal<readonly FieldMessage[]>([]);
  /** The valid opening balance: neither a correction nor corrected. */
  readonly validOpening = computed(() => this.account()?.lines.find((l) => l.kind === 'OPENING' && !l.correctsId && !l.correctedById) ?? null);
  readonly openingText = computed(() => {
    const o = this.validOpening();
    return o ? this.text('OPENING_NOW', { balance: balanceText(dec(o.amount), this.text), since: formatDateOnly(o.owedSince ?? o.day), by: o.createdBy }) : '';
  });

  readonly rows = computed<readonly Row[]>(() => (this.account()?.lines ?? []).map((l) => this.row(l, this.text)));
  /** The printed statement: the same rows in English, like every paper this app prints (D9). */
  readonly printed = computed(() => {
    const a = this.account();
    return a && {
      balance: balanceText(dec(a.balance), this.english),
      rows: a.lines.map((l) => this.row(l, this.english)),
      open: a.open.map((d) => this.openRow(d, this.english)),
    };
  });
  readonly view = computed(() => {
    const a = this.account();
    if (!a) return null;
    const balance = dec(a.balance);
    return {
      name: a.name, code: a.partyCode, phone: a.phone, address: a.address, today: formatDateOnly(a.today),
      balance: balanceText(balance, this.text), owes: balance.compare(Decimal.ZERO) > 0, credit: balance.compare(Decimal.ZERO) < 0,
      limit: money(a.creditLimit),
      // Beside the account, never set off.
      supplier: a.supplierBalance ? this.text(a.supplierBalance > 0 ? 'ACCOUNT_WE_OWE_THEM' : 'ACCOUNT_WE_PAID_AHEAD', { amount: money(dec(a.supplierBalance).abs().toNumber()) }) : null,
      open: a.open.map((d) => this.openRow(d, this.text)),
      samePhone: a.samePhone.map((s) => this.text('ACCOUNT_SAME_PHONE', {
        who: s.name ? `${s.name} (${s.partyCode})` : this.text('UDHAAR_OTHER_BRANCH_CUSTOMER'), balance: balanceText(dec(s.balance), this.text),
      })),
    };
  });

  readonly canPayBack = computed(() => this.mayPayBack && !!this.view()?.credit);
  readonly canOpen = computed(() => this.mayOpen && !!this.account());
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), this.opening() ? ['saveOpening', 'cancelOpening'] : [
    ...(this.account() ? [...(this.mayReceive ? ['receive'] : []), ...(this.canPayBack() ? ['payBack'] : []), 'print', ...(this.mayOpen ? ['opening'] : [])] : []),
    'otherCustomer', 'reload',
  ]));

  private request = 0;
  private readonly form = viewChild.required<CfForm>('customerForm');
  private readonly openingForm = viewChild<CfForm>('openingForm');
  private readonly grid = viewChild<CfGrid>('grid');
  private readonly paper = viewChild<ElementRef<HTMLElement>>('paper');

  constructor() {
    const destroyRef = inject(DestroyRef);
    const calm = computed(() => !this.busy() && !this.opening());
    const ready = computed(() => calm() && !!this.account());
    const go = (path: string) => { void this.router.navigate([path], { queryParams: { party: this.account()!.partyId } }); };
    this.registry.register([
      { id: 'receive', label: 'RECEIPT_NEW', shortcut: this.keys.receive, enabled: computed(() => this.mayReceive && ready()), run: () => go('/udhaar/receipt/new') },
      { id: 'payBack', label: 'PAY_BACK_NEW', shortcut: this.keys.payBack, enabled: computed(() => this.canPayBack() && ready()), run: () => go('/udhaar/pay-back/new') },
      { id: 'opening', label: 'OPENING_TITLE', shortcut: this.keys.opening, enabled: computed(() => this.canOpen() && ready()), run: () => this.startOpening() },
      { id: 'saveOpening', label: 'OPENING_SAVE', shortcut: this.keys.save, enabled: computed(() => !!this.opening() && !this.busy()), run: () => this.saveOpening() },
      { id: 'cancelOpening', label: 'BILL_BACK', shortcut: this.cfKeys.cancel, enabled: computed(() => !!this.opening() && !this.busy()), run: () => this.opening.set(null) },
      { id: 'print', label: 'BILL_PRINT', shortcut: this.keys.print, enabled: computed(() => !!this.account() && !this.printing()), run: () => this.print() },
      { id: 'otherCustomer', label: 'ACCOUNT_OTHER', shortcut: this.cfKeys.newRecord, enabled: calm, run: () => { this.form().focusField('partyId'); } },
      { id: 'reload', label: 'BILLS_RELOAD', shortcut: this.keys.reload, enabled: computed(() => ready() || (calm() && !!this.id())), run: () => void this.load(Number(this.id())) },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);

    effect(() => {
      const id = Number(this.id());
      untracked(() => {
        if (id) void this.load(id);
        else afterNextRender(() => this.form().focusFirst(), { injector: this.injector });
      });
    });
    const picked = computed(() => this.customer()['partyId']);
    effect(() => {
      const partyId = picked();
      // Another customer picked: their own address, so Back and a reload work.
      untracked(() => { if (typeof partyId === 'number' && partyId !== Number(this.id())) void this.router.navigate(['/udhaar/account', partyId]); });
    });
  }

  private async load(id: number): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    this.error.set(null);
    this.notice.set(null);
    try {
      const account = await this.api.account(id);
      if (mine !== this.request) return;
      this.account.set(account);
      this.customerInitial.set({ partyId: id, partyName: account.name, phone: account.phone });
      afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      if (mine !== this.request) return;
      this.account.set(null);
      this.error.set(this.failureText(error));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  /** Enter or a double click: the document, when it is this branch's. */
  open(row: Row): void {
    const line = this.account()?.lines.find((l) => l.id === row['id']);
    if (line?.invoiceId) void this.router.navigate(['/sales/bill', line.invoiceId]);
    else if (line?.receiptId) void this.router.navigate(['/udhaar/receipts', line.receiptId]);
    else this.notice.set(this.text(line?.kind === 'OPENING' ? 'ACCOUNT_OPENING_NO_DOC' : 'ACCOUNT_OTHER_BRANCH_DOC', { branch: line?.branchName }));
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

  private startOpening(): void {
    this.openingValue.set({});
    this.openingMessages.set([]);
    this.error.set(null);
    this.opening.set(this.validOpening() ? 'correct' : 'enter');
    afterNextRender(() => this.openingForm()?.focusFirst(), { injector: this.injector });
  }

  /** A lost answer leaves the form as it is: F9 again answers the account, never a second opening balance. */
  private async saveOpening(): Promise<void> {
    const form = this.openingForm();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    const id = this.account()!.partyId;
    const v = this.openingValue();
    const note = typeof v['note'] === 'string' && v['note'].trim() ? v['note'].trim() : null;
    this.busy.set(true);
    this.error.set(null);
    this.openingMessages.set([]);
    try {
      const account = this.opening() === 'correct' ? await this.api.correctOpening(id, note!)
        : await this.api.saveOpening(id, { owes: v['side'] === 'OWES', amount: dec(v['amount']).toString(2), since: String(v['since']), note, cash: v['side'] === 'ADVANCE' ? dec(v['cash']).toString(2) : null });
      this.account.set(account);
      this.opening.set(null);
      afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      const failure = failureOf(error);
      if (failure.unknown) return void this.error.set(serverErrorText(failure) ?? this.text('OPENING_UNKNOWN', { key: this.keys.save }));
      const inline = failure.messages.filter((m) => m.field && this.openingEntity().fields.some((f) => f.name === m.field));
      this.openingMessages.set(inline.map((m) => ({ code: m.code, text: m.text, field: m.field!, displayType: 'INLINE' })));
      const rest = failure.messages.filter((m) => !inline.includes(m)).map((m) => m.text).join(' ');
      if (rest) this.error.set(rest);
    } finally {
      this.busy.set(false);
    }
  }

  private row(l: AccountLine, text: Resolve): Row {
    const amount = dec(l.amount);
    const owed = amount.compare(Decimal.ZERO) > 0;
    const docOf = (id: number | null) => {
      const other = this.account()!.lines.find((x) => x.id === id);
      return other ? docText(other, text) : '';
    };
    return {
      id: l.id, day: l.day, branchName: l.branchName, createdBy: l.createdBy,
      doc: [docText(l, text), l.mode && text(`PAY_MODE_${l.mode}`)].filter(Boolean).join(' · '),
      owed: owed ? amount.toNumber() : null, paid: owed ? null : amount.abs().toNumber(),
      balanceText: balanceText(dec(l.balance), text),
      marks: [
        l.correctsId && l.kind !== 'BILL_VOID' ? text('ACCOUNT_CORRECTS', { doc: docOf(l.correctsId) }) : null,
        l.correctedById ? text(l.kind === 'BILL' ? 'ACCOUNT_CANCELLED' : 'ACCOUNT_CORRECTED', { doc: docOf(l.correctedById) }) : null,
        l.owedSince ? text('ACCOUNT_OWED_SINCE', { day: formatDateOnly(l.owedSince) }) : null,
        l.cashPart ? text('ACCOUNT_CASH_PART', { amount: money(l.cashPart) }) : null,
        l.note,
      ].filter(Boolean).join(' · '),
    };
  }

  private openRow(d: Account['open'][number], text: Resolve) {
    return { id: d.id, doc: docText(d, text), branch: d.branchName, since: formatDateOnly(d.since), days: d.days, due: money(d.due) };
  }

  readonly money = money;
  readonly dayText = (day: unknown): string => formatDateOnly(day as string);
  private readonly text = (code: string, params?: Record<string, unknown>): string => this.messages.resolve(code, params).text;

  private readonly english: Resolve = (code, params) => this.messages.resolveEnglish(code, params);

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('BILL_NO_ANSWER'));
  }
}
