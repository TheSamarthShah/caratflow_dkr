import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, formatNumber } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { OneWrite } from '../../../core/data/one-write';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { CORRECT_FORM, CORRECT_LAYOUT } from '../../udhaar/udhaar.defs';
import { dec } from '../../udhaar/udhaar-text';
import { PurchaseApi, SupplierAccount, SupplierAccountLine, SupplierOpeningRequest } from '../purchase-api';
import { ACCOUNT_SUPPLIER, ACCOUNT_SUPPLIER_LAYOUT, SUPPLIER_LINES, SUPPLIER_OPENING, SUPPLIER_OPENING_LAYOUT } from '../purchase.defs';
import { supplierBalance } from '../supplier-text';

type Row = Record<string, unknown>;
/** What F9 sends: the same body again after a lost answer. */
type Opening = { kind: 'enter'; body: SupplierOpeningRequest } | { kind: 'takeBack'; body: { saveKey: string; note: string } };
export const SUPPLIER_ACCOUNT_KEYS = { pay: 'Alt+P', opening: 'Alt+O', goodsBack: 'Alt+G', moneyBack: 'Alt+M', save: 'F9' };

/**
 * What the shop owes one supplier (D27), over all branches: bills, payments and what was owed before CaratFlow, with what is still due on
 * each. The same party's account as a customer stands beside it and is never set off. Alt+P pays, Alt+G
 * sends goods back, and while the supplier holds money of ours Alt+M records what they give back. OWNER and ADMIN enter the opening
 * balance here (Alt+O), once per supplier; a wrong one is taken back and entered again.
 */
@Component({
  selector: 'app-supplier-account',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './account.html',
  styleUrl: './account.scss',
})
export class SupplierAccountPage {
  /** From the route; absent on `/purchases/accounts`. */
  readonly id = input<string>();

  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly entity = ACCOUNT_SUPPLIER;
  readonly layout = ACCOUNT_SUPPLIER_LAYOUT;
  readonly def = SUPPLIER_LINES;
  readonly keys = SUPPLIER_ACCOUNT_KEYS;
  private readonly session = inject(SessionService);
  readonly mayPay = this.session.can(Permission.purchasePay);
  readonly mayReturn = this.session.can(Permission.purchaseReturn);
  readonly mayOpen = this.session.can(Permission.purchaseOpening);

  /** 'enter': a new opening balance; 'takeBack': the valid one. */
  readonly opening = signal<Opening['kind'] | null>(null);
  readonly openingEntity = computed(() => (this.opening() === 'takeBack' ? CORRECT_FORM : SUPPLIER_OPENING));
  readonly openingLayout = computed(() => (this.opening() === 'takeBack' ? CORRECT_LAYOUT : SUPPLIER_OPENING_LAYOUT));
  readonly openingValue = signal<Row>({});
  readonly write = new OneWrite<Opening>((field) => this.openingEntity().fields.some((f) => f.name === field), () => this.text('CASH_NO_ANSWER'));
  private saveKey = newUuid();

  readonly initial = signal<Row>({});
  readonly picked = signal<Row>({});
  readonly account = signal<SupplierAccount | null>(null);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  /** Only what the supplier holds of ours can come back. */
  readonly canMoneyBack = computed(() => this.mayReturn && (this.account()?.balance ?? 0) < 0);
  readonly rows = computed<readonly Row[]>(() => {
    const due = new Map(this.account()?.open.map((d) => [d.entryId, d.due]));
    return (this.account()?.lines ?? []).map((l) => ({ ...l, doc: this.docOf(l), due: due.get(l.id) ?? null, marks: this.marksOf(l) }));
  });
  readonly view = computed(() => {
    const a = this.account();
    return a && {
      name: `${a.name} (${a.partyCode})`, phone: a.phone, balance: supplierBalance(a.balance, this.text), inactive: !a.isActive,
      customer: a.customerBalance ? this.text(a.customerBalance > 0 ? 'SUPPLIER_OWES_US' : 'SUPPLIER_CREDIT', { amount: formatNumber(Math.abs(a.customerBalance), 2) }) : null,
    };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), this.opening() ? ['saveOpening', 'cancelOpening'] : ['pay', 'goodsBack', ...(this.canMoneyBack() ? ['moneyBack'] : []), 'opening', 'other']));

  private request = 0;
  private readonly form = viewChild.required<CfForm>('form');
  private readonly grid = viewChild<CfGrid>('grid');
  private readonly openingForm = viewChild<CfForm>('openingForm');

  constructor() {
    const destroyRef = inject(DestroyRef);
    const calm = computed(() => !this.loading() && !this.opening());
    const ready = computed(() => calm() && !!this.account()?.isActive);
    this.registry.register([
      {
        id: 'pay', label: 'SUPPLIER_PAY', shortcut: this.keys.pay, enabled: computed(() => this.mayPay && ready()),
        run: () => { void this.router.navigate(['/purchases/pay'], { queryParams: { supplier: this.account()!.supplierId } }); },
      },
      {
        id: 'goodsBack', label: 'RETURN_TITLE', shortcut: this.keys.goodsBack, enabled: computed(() => this.mayReturn && ready()),
        run: () => { void this.router.navigate(['/purchases/return'], { queryParams: { supplier: this.account()!.supplierId } }); },
      },
      {
        id: 'moneyBack', label: 'MONEY_BACK_TITLE', shortcut: this.keys.moneyBack, enabled: computed(() => calm() && this.canMoneyBack()),
        run: () => { void this.router.navigate(['/purchases/money-back'], { queryParams: { supplier: this.account()!.supplierId } }); },
      },
      { id: 'opening', label: 'OPENING_TITLE', shortcut: this.keys.opening, enabled: computed(() => this.mayOpen && ready()), run: () => this.startOpening() },
      { id: 'saveOpening', label: 'OPENING_SAVE', shortcut: this.keys.save, enabled: computed(() => !!this.opening() && !this.write.busy()), run: () => this.saveOpening() },
      { id: 'cancelOpening', label: 'BILL_BACK', shortcut: inject(CF_KEYMAP).cancel, enabled: computed(() => !!this.opening() && !this.write.locked()), run: () => this.opening.set(null) },
      { id: 'other', label: 'SUPPLIER_OTHER', shortcut: inject(CF_KEYMAP).newRecord, enabled: calm, run: () => { this.form().focusField('supplierId'); } },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    effect(() => {
      const id = Number(this.id());
      untracked(() => {
        if (id) void this.load(id);
        else afterNextRender(() => this.form().focusFirst(), { injector: this.injector });
      });
    });
    const supplier = computed(() => this.picked()['supplierId']);
    effect(() => {
      const id = supplier();
      // Another supplier picked: their own address, so Back and a reload work.
      untracked(() => { if (typeof id === 'number' && id !== Number(this.id())) void this.router.navigate(['/purchases/accounts', id]); });
    });
  }

  open(row: Row): void {
    if (row['billId']) void this.router.navigate(['/purchases', row['billId']]);
    else if (row['paymentId']) void this.router.navigate(['/purchases/payments', row['paymentId']]);
    else if (row['returnId']) void this.router.navigate(['/purchases/returns', row['returnId']]);
    else if (row['moneyBackId']) void this.router.navigate(['/purchases/money-back', row['moneyBackId']]);
    else this.notice.set(this.text(row['kind'] === 'OPENING' ? 'ACCOUNT_OPENING_NO_DOC' : 'ACCOUNT_OTHER_BRANCH_DOC', { branch: row['branchName'] }));
  }

  private docOf(l: SupplierAccountLine): string {
    if (l.kind === 'BILL') return l.docNo!;
    if (l.kind === 'BILL_CANCEL') return this.text('PURCHASE_ACCOUNT_CANCEL', { no: l.docNo });
    const doc = l.kind === 'OPENING' ? this.text('SUPPLIER_KIND_OPENING') : l.kind === 'RETURN' ? this.text('SUPPLIER_KIND_RETURN', { no: l.docNo })
      : this.text(l.kind === 'MONEY_BACK' ? 'SUPPLIER_KIND_MONEY_BACK_MODE' : 'SUPPLIER_KIND_PAYMENT', { no: l.docNo, mode: this.text(`PAY_MODE_${l.mode}`) });
    return l.takesBack ? this.text('SUPPLIER_TAKES_BACK', { no: doc }) : doc;
  }

  private marksOf(l: SupplierAccountLine): string {
    return [
      l.takenBack ? this.text(l.kind === 'BILL' ? 'PURCHASE_CANCELLED_MARK' : 'SUPPLIER_TAKEN_BACK') : null,
      l.reference, l.chequeDate && this.text('SUPPLIER_CHEQUE_DATED', { day: formatDateOnly(l.chequeDate) }),
      l.stoodOn && this.text('SUPPLIER_STOOD_ON', { day: formatDateOnly(l.stoodOn) }), l.note,
    ].filter(Boolean).join(' · ');
  }

  private startOpening(): void {
    this.openingValue.set({});
    this.write.error.set(null);
    this.write.inline.set([]);
    this.saveKey = newUuid();
    this.opening.set(this.account()!.hasOpening ? 'takeBack' : 'enter');
    afterNextRender(() => this.openingForm()?.focusFirst(), { injector: this.injector });
  }

  private async saveOpening(): Promise<void> {
    let sent = this.write.lost();
    if (!sent) {
      const form = this.openingForm()!;
      if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
      const v = this.openingValue();
      const note = typeof v['note'] === 'string' && v['note'].trim() ? v['note'].trim() : null;
      sent = this.opening() === 'takeBack' ? { kind: 'takeBack', body: { saveKey: this.saveKey, note: note! } } : {
        kind: 'enter',
        body: {
          saveKey: this.saveKey, weOwe: v['side'] === 'OWE', amount: dec(v['amount']).toString(2), stoodOn: String(v['stoodOn']),
          payBy: v['side'] === 'OWE' ? (v['payBy'] as string) || null : null, note,
        },
      };
    }
    const id = this.account()!.supplierId;
    await this.write.run(sent, (s) => (s.kind === 'enter' ? this.api.saveOpening(id, s.body) : this.api.takeOpeningBack(id, s.body)), (account) => {
      this.account.set(account);
      this.opening.set(null);
      afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    });
  }

  private async load(id: number): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    this.error.set(null);
    this.notice.set(null);
    this.opening.set(null);
    try {
      const account = await this.api.account(id);
      if (mine !== this.request) return;
      this.account.set(account);
      this.initial.set({ supplierId: id, supplierName: account.name });
      afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      if (mine !== this.request) return;
      this.account.set(null);
      const failure = failureOf(error);
      this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('CASH_NO_ANSWER')));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  private readonly text = (code: string, params?: Record<string, unknown>): string => this.messages.resolve(code, params).text;
}
