import { afterNextRender, Component, computed, DestroyRef, inject, Injector, signal, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { money } from '../../udhaar/udhaar-text';
import { PurchaseApi, SupplierPaymentList } from '../purchase-api';
import { PAYMENTS_FILTER, PAYMENTS_FILTER_LAYOUT, PAYMENTS_GRID } from '../purchase.defs';
import { MONEY_BACK_GRID } from '../return.defs';
import { SupplierListsState } from '../supplier-lists.state';

type Row = Record<string, unknown>;
export const PAYMENTS_KEYS = { search: 'F9' };

/**
 * This branch's payments to suppliers (D27): what the owner lays beside the bank statement, with the sum of each mode. Or the cheques dated
 * today or later that were not taken back, so that enough money is in the bank on their day. Enter opens the payment.
 */
@Component({
  selector: 'app-supplier-payments',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './payments.html',
  styleUrl: '../bills/bills.scss',
})
export class SupplierPayments {
  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly state = inject(SupplierListsState);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = PAYMENTS_KEYS;
  readonly mayPay = inject(SessionService).can(Permission.purchasePay);
  readonly filterEntity = PAYMENTS_FILTER;
  readonly filterLayout = PAYMENTS_FILTER_LAYOUT;
  readonly def = PAYMENTS_GRID;
  readonly moneyBackDef = MONEY_BACK_GRID;

  private readonly saved = this.state.restore('payments');
  readonly initial = signal<Row>(this.saved?.filters ?? {});
  readonly filter = signal<Row>({});
  private applied: Row = this.saved?.filters ?? { show: 'DAYS' };
  private readonly answer = signal<SupplierPaymentList | null>(null);
  readonly cheques = signal(this.applied['show'] === 'CHEQUES');
  readonly rows = computed<readonly Row[]>(() => (this.answer()?.rows ?? []).map((r) => ({
    ...r, modeText: this.text(`PAY_MODE_${r.mode}`),
    marks: r.correctsNo ? this.text('SUPPLIER_TAKES_BACK', { no: r.correctsNo }) : r.correctedByNo ? this.text('SUPPLIER_TAKEN_BACK_BY', { no: r.correctedByNo }) : '',
  })));
  /** What suppliers gave back in the same days: apart, so the sums above stay what the shop paid. */
  readonly moneyBack = computed<readonly Row[]>(() => (this.answer()?.moneyBack ?? []).map((r) => ({
    ...r, modeText: this.text(`PAY_MODE_${r.mode}`),
    marks: r.correctsNo ? this.text('SUPPLIER_TAKES_BACK', { no: r.correctsNo }) : r.correctedByNo ? this.text('SUPPLIER_TAKEN_BACK_BY', { no: r.correctedByNo }) : '',
  })));
  readonly days = computed(() => {
    const a = this.answer();
    return a && !this.cheques() ? { from: formatDateOnly(a.from), to: formatDateOnly(a.to) } : null;
  });
  readonly sums = computed(() => (this.answer()?.sums ?? []).map((s) => this.text(s.takenBack ? 'SUPPLIER_MODE_SUM_BACK' : 'SUPPLIER_MODE_SUM', {
    mode: this.text(`PAY_MODE_${s.mode}`), count: s.payments, paid: money(s.paid), back: money(s.takenBack),
  })));
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['search', 'newPayment']));
  readonly status = computed(() => [this.text('CF_RECORD_COUNT', { count: this.rows().length })]);
  private readonly form = viewChild<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');
  private request = 0;
  private reselect: number | null = this.saved?.openedId ?? null;
  private openedId: number | null = null;

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'search', label: 'CASH_SEARCH', shortcut: this.keys.search, enabled: computed(() => !this.loading()), run: () => this.search() },
      { id: 'newPayment', label: 'SUPPLIER_PAY_TITLE', shortcut: this.cfKeys.newRecord, enabled: signal(this.mayPay), run: () => { void this.router.navigate(['/purchases/pay']); } },
    ], { destroyRef });
    destroyRef.onDestroy(() => {
      this.request++;
      this.state.save('payments', { filters: this.applied, query: null, openedId: this.openedId });
    });
    void this.load(true);
  }

  open(row: Row): void {
    this.openedId = Number(row['id']);
    void this.router.navigate(['/purchases/payments', this.openedId]);
  }

  openMoneyBack(row: Row): void {
    void this.router.navigate(['/purchases/money-back', row['id']]);
  }

  async search(): Promise<void> {
    const form = this.form();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    this.applied = { ...this.filter() };
    await this.load(false);
  }

  private async load(first: boolean): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    const f = this.applied;
    const cheques = f['show'] === 'CHEQUES';
    try {
      // A hidden box may still hold what was typed before: it is not sent.
      const answer = await this.api.payments({
        show: cheques ? 'CHEQUES' : 'DAYS', from: cheques ? null : (f['from'] as string) || null, to: cheques ? null : (f['to'] as string) || null,
        mode: cheques ? null : (f['mode'] as string) || null, supplierId: (f['supplierId'] as number) || null,
      });
      if (mine !== this.request) return;
      this.cheques.set(cheques);
      this.answer.set(answer);
      this.error.set(null);
      const id = this.reselect;
      this.reselect = null;
      if (first) {
        afterNextRender(() => {
          if (id !== null && answer.rows.some((r) => r.id === id)) this.grid()?.focusCell(id, 'paymentNo');
          else this.grid()?.focusFirst();
        }, { injector: this.injector });
      }
    } catch (error) {
      if (mine !== this.request) return;
      const failure = failureOf(error);
      this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('CASH_NO_ANSWER')));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
