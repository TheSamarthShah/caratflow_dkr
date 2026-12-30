import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, Decimal, FieldMessage } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { OneWrite } from '../../../core/data/one-write';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { dec, money } from '../../udhaar/udhaar-text';
import { MoneyBackAnswer, MoneyBackRequest, PurchaseApi, SupplierAccount } from '../purchase-api';
import { MONEY_BACK_FORM, MONEY_BACK_LAYOUT } from '../return.defs';
import { supplierBalance } from '../supplier-text';

type Row = Record<string, unknown>;
export const MONEY_BACK_KEYS = { save: 'F9', retry: 'Alt+R', account: 'Alt+U' };

/**
 * Money a supplier gives back (D27 step 3): never more than the advance of ours they hold, in one mode. F9 shows it in words, F9 again saves
 * it. The server works out the advance again, and cash also stands under the limit for cash from one person (section 186).
 */
@Component({
  selector: 'app-supplier-money-back',
  imports: [CfBanner, CfForm, CfStatusBar, MsgPipe],
  templateUrl: './money-back.html',
  styleUrl: '../pay/pay.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)' },
})
export class SupplierMoneyBack {
  /** `?supplier=9`, from the account. */
  readonly supplier = input<string>();

  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly confirm = inject(CfConfirm);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = MONEY_BACK_KEYS;
  readonly entity = MONEY_BACK_FORM;
  readonly layout = MONEY_BACK_LAYOUT;

  readonly initial = signal<Row>({});
  readonly value = signal<Row>({});
  readonly account = signal<SupplierAccount | null>(null);
  readonly problem = signal<string | null>(null);
  private readonly checks = signal<readonly FieldMessage[]>([]);
  readonly write = new OneWrite<MoneyBackRequest>(MONEY_BACK_FORM.fields.map((f) => f.name), () => this.text('BILL_NO_ANSWER'));
  readonly formMessages = computed(() => [...this.checks(), ...this.write.inline()]);
  readonly prompt = signal<{ title: string; lines: string[] } | null>(null);
  readonly locked = computed(() => this.write.locked() || !!this.prompt());

  /** What the supplier holds of ours; zero while the shop owes them. */
  private readonly advance = computed(() => {
    const balance = dec(this.account()?.balance);
    return balance.compare(Decimal.ZERO) < 0 ? balance.abs() : Decimal.ZERO;
  });
  readonly view = computed(() => {
    const a = this.account();
    return a && { now: supplierBalance(a.balance, this.text), none: this.advance().isZero(), inactive: !a.isActive };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), this.prompt() ? ['confirmMoneyBack', 'cancelMoneyBack'] : ['retry', 'saveMoneyBack', 'account']));

  private saveKey = newUuid();
  private request = 0;
  private stored = false;
  private closePrompt: (() => void) | null = null;
  private readonly form = viewChild.required<CfForm>('form');
  private readonly promptPanel = viewChild<ElementRef<HTMLElement>>('promptPanel');

  constructor() {
    const destroyRef = inject(DestroyRef);
    const free = computed(() => !this.locked());
    this.registry.register([
      { id: 'saveMoneyBack', label: 'MONEY_BACK_SAVE', shortcut: this.keys.save, enabled: free, run: () => this.ask() },
      { id: 'retry', label: 'BILL_RETRY', shortcut: this.keys.retry, enabled: computed(() => !this.write.busy() && !!this.write.lost()), run: () => this.send(this.write.lost()!) },
      {
        id: 'account', label: 'SUPPLIER_ACCOUNT_TITLE', shortcut: this.keys.account, enabled: computed(() => free() && !!this.account()),
        run: () => { void this.router.navigate(['/purchases/accounts', this.account()!.supplierId]); },
      },
    ], { destroyRef });
    destroyRef.onDestroy(() => {
      this.request++;
      this.closePrompt?.();
    });
    effect(() => {
      const id = Number(this.supplier());
      untracked(() => { if (id) void this.open(id); });
    });
    const picked = computed(() => (typeof this.value()['supplierId'] === 'number' ? (this.value()['supplierId'] as number) : null));
    effect(() => {
      const id = picked();
      untracked(() => { if (id !== (this.account()?.supplierId ?? null)) void this.read(id); });
    });
    afterNextRender(() => { if (!this.supplier()) this.form().focusFirst(); });
  }

  private async open(id: number): Promise<void> {
    if (!(await this.read(id))) return;
    this.initial.set({ supplierId: id, supplierName: this.account()!.name });
    afterNextRender(() => this.form().focusField('amount'), { injector: this.injector });
  }

  private async read(id: number | null): Promise<boolean> {
    const mine = ++this.request;
    this.problem.set(null);
    if (id === null) {
      this.account.set(null);
      return false;
    }
    try {
      const account = await this.api.account(id);
      if (mine !== this.request) return false;
      this.account.set(account);
      return true;
    } catch (error) {
      if (mine !== this.request) return false;
      this.account.set(null);
      const failure = failureOf(error);
      this.problem.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('BILL_NO_ANSWER')));
      return false;
    }
  }

  /** First F9: what will be written. Nothing is saved yet. */
  private async ask(): Promise<void> {
    this.write.error.set(null);
    this.write.inline.set([]);
    this.checks.set([]);
    this.problem.set(null);
    const form = this.form();
    if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
    const [account, value] = [this.account(), this.value()];
    if (!account || account.supplierId !== value['supplierId']) return; // still being read, or it failed and says so
    const amount = dec(value['amount']);
    const wrong = amount.isZero() ? this.text('RECEIPT_NO_AMOUNT')
      : amount.compare(this.advance()) > 0 ? this.text('MONEY_BACK_TOO_MUCH', { advance: money(this.advance().toNumber()) }) : null;
    if (wrong) {
      this.checks.set([{ code: 'MONEY_BACK_TOO_MUCH', text: wrong, field: 'amount', displayType: 'INLINE' }]);
      return void form.focusField('amount');
    }
    this.prompt.set({
      title: this.text('MONEY_BACK_ASK', { amount: money(amount.toNumber()), mode: this.text(`PAY_MODE_${value['mode']}`), supplier: account.name }),
      lines: [
        ...(value['mode'] === 'CHEQUE' ? [this.text('SUPPLIER_CHEQUE_DATED', { day: formatDateOnly(value['chequeDate'] as string) })] : []),
        this.text('SUPPLIER_AFTER', { balance: supplierBalance(dec(account.balance).plus(amount).toNumber(), this.text) }),
      ],
    });
    // A modal scope: only a FRESH F9 saves (releaseFirst: a held key never does) and only Esc goes back. Enter does nothing.
    const unregister = this.registry.register([
      { id: 'confirmMoneyBack', label: 'MONEY_BACK_SAVE', enabled: signal(true), shortcut: this.keys.save, releaseFirst: true, run: () => { void this.save(); } },
      { id: 'cancelMoneyBack', label: 'BILL_BACK', enabled: signal(true), shortcut: this.cfKeys.cancel, run: () => this.cancel() },
    ], { modal: true });
    this.closePrompt = () => {
      unregister();
      this.closePrompt = null;
      this.prompt.set(null);
    };
    afterNextRender(() => this.promptPanel()?.nativeElement.focus(), { injector: this.injector });
  }

  private cancel(): void {
    this.closePrompt?.();
    afterNextRender(() => this.form().focusField('amount'), { injector: this.injector });
  }

  /** Second F9. */
  private async save(): Promise<void> {
    if (!this.closePrompt) return;
    this.closePrompt();
    const v = this.value();
    const line = (name: string) => (typeof v[name] === 'string' && (v[name] as string).trim() ? (v[name] as string).trim() : null);
    await this.send({
      saveKey: this.saveKey, supplierId: v['supplierId'] as number, mode: String(v['mode']), amount: dec(v['amount']).toString(2),
      reference: line('reference'), chequeDate: v['mode'] === 'CHEQUE' ? line('chequeDate') : null, note: line('note'),
    });
  }

  private async send(body: MoneyBackRequest): Promise<void> {
    let answer: MoneyBackAnswer | null = null;
    if (await this.write.run(body, (b) => this.api.saveMoneyBack(b), (a) => { answer = a; })) return this.saved(answer!);
    if (this.write.lost()) return;
    await this.read(this.account()?.supplierId ?? null); // refused: the advance as it is now
    if (this.write.inline().length) afterNextRender(() => this.form().focusFirstError(), { injector: this.injector });
  }

  private async saved(answer: MoneyBackAnswer): Promise<void> {
    this.stored = true;
    const shown = await this.router.navigate(['/purchases/money-back', answer.moneyBack.id], { replaceUrl: true, state: { moneyBackDifferent: answer.different } }).catch(() => false);
    if (shown) return;
    // Its page did not load: say it is saved, or it is written a second time.
    this.stored = false;
    this.saveKey = newUuid();
    this.initial.set({});
    this.account.set(null);
    this.problem.set(this.text('MONEY_BACK_SAVED_NO', { no: answer.moneyBack.moneyBackNo }));
  }

  hasUnsavedChanges(): boolean {
    return !this.stored && (this.write.locked() || this.form().dirty());
  }

  async mayLeave(): Promise<boolean> {
    if (!this.hasUnsavedChanges()) return true;
    if (!this.write.locked()) return this.confirm.discardChanges();
    return this.confirm.ask({ title: 'MONEY_BACK_UNKNOWN_TITLE', message: 'MONEY_BACK_LEAVE_UNKNOWN', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
  }

  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedChanges()) event.preventDefault();
  }

  private readonly text = (code: string, params?: Record<string, unknown>): string => this.messages.resolve(code, params).text;
}
