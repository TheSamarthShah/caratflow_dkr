import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, GridQuery } from '@cf/ui/core';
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
import { DueShow, DueWhen, PurchaseApi, SupplierDueAnswer } from '../purchase-api';
import { DUE_FILTER, DUE_FILTER_LAYOUT, DUE_GRIDS } from '../purchase.defs';
import { SupplierListsState } from '../supplier-lists.state';
import { debtText } from '../supplier-text';

type Row = Record<string, unknown>;
const FIRST_PAGE: GridQuery = { sort: [], filters: {}, match: 'all', page: { index: 0, size: 50 } };

/**
 * What the shop must pay its suppliers, and when (D27): per bill, per supplier, or who holds an advance of ours. Enter pays the row; for
 * AUDITOR, an advance or a supplier who is not active it opens the account. The list keeps its place for the way back.
 */
@Component({
  selector: 'app-supplier-due',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './due.html',
  styleUrl: '../bills/bills.scss',
})
export class SupplierDue {
  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly state = inject(SupplierListsState);
  private readonly mayPay = inject(SessionService).can(Permission.purchasePay);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly filterEntity = DUE_FILTER;
  readonly filterLayout = DUE_FILTER_LAYOUT;

  private readonly saved = this.state.restore('due');
  readonly initial = signal<Row>(this.saved?.filters ?? {});
  readonly filter = signal<Row>({});
  readonly applied = signal<Row>(this.saved?.filters ?? { show: 'BILL' });
  readonly query = signal<GridQuery>(this.saved?.query ?? FIRST_PAGE);
  readonly answer = signal<(SupplierDueAnswer & { count: number }) | null>(null);
  /** Which list the answer on the screen is, so its headings never change before its rows do. */
  readonly show = signal<DueShow>((this.saved?.filters['show'] as DueShow) ?? 'BILL');
  readonly def = computed(() => DUE_GRIDS[this.show()]);
  readonly rows = computed<readonly Row[]>(() => {
    const a = this.answer();
    if (!a) return [];
    const marks = (active: boolean) => (active ? '' : this.text('SUPPLIER_NOT_ACTIVE'));
    if (this.show() === 'SUPPLIER') return a.suppliers.map((s) => ({ ...s, marks: marks(s.isActive) }));
    if (this.show() === 'ADVANCE') return a.advances.map((s) => ({ ...s, marks: marks(s.isActive) }));
    return a.bills.map((b) => ({ ...b, doc: debtText(b, this.text), whenText: this.when(b.when, b.days), marks: marks(b.isActive) }));
  });
  /** All four parts, also while one is filtered. */
  readonly sums = computed(() => (this.answer()?.sums ?? []).map((s) => ({
    when: s.when, text: this.text('SUPPLIER_DUE_SUM', { when: this.text(`SUPPLIER_DUE_${s.when}`), count: s.debts, amount: money(s.amount) }),
  })));
  readonly total = computed(() => {
    const a = this.answer();
    return a && this.text(this.show() === 'ADVANCE' ? 'SUPPLIER_ADVANCE_TOTAL' : 'SUPPLIER_DUE_TOTAL', { amount: money(a.total) });
  });
  readonly enterHint = computed(() => (this.mayPay && this.show() !== 'ADVANCE' ? 'SUPPLIER_DUE_ENTER_PAYS' : 'SUPPLIER_DUE_ENTER_OPENS'));
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['search']));

  private readonly form = viewChild.required<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');
  private request = 0;
  private first = true;
  private reselect: number | null = this.saved?.openedId ?? null;
  private openedId: number | null = null;

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'search', label: 'BILLS_SEARCH', shortcut: this.keys.run, enabled: computed(() => !this.loading()), run: () => this.search() },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', shortcut: this.keys.nextPart, enabled: signal(true), run: () => this.otherPart() },
      { id: 'prevPart', label: 'ACTION_PREV_PART', shortcut: this.keys.prevPart, enabled: signal(true), run: () => this.otherPart() },
    ], { destroyRef });
    destroyRef.onDestroy(() => {
      this.request++;
      this.state.save('due', { filters: this.applied(), query: this.query(), openedId: this.openedId });
    });
    effect(() => {
      const filters = this.applied();
      const query = this.query();
      untracked(() => void this.load(filters, query));
    });
  }

  async search(): Promise<void> {
    if (!(await this.form().flush())) return;
    if (!this.form().submit()) return void this.form().focusFirstError();
    this.applied.set({ ...this.filter() });
    this.query.update((q) => ({ ...q, page: q.page ? { ...q.page, index: 0 } : q.page }));
  }

  open(row: Row): void {
    this.openedId = Number(row[this.def().entity.rowKey]);
    const supplier = Number(row['supplierId']);
    if (this.mayPay && row['isActive'] && this.show() !== 'ADVANCE') {
      void this.router.navigate(['/purchases/pay'], { queryParams: { supplier, ...(this.show() === 'BILL' ? { debt: row['entryId'] } : {}) } });
    } else void this.router.navigate(['/purchases/accounts', supplier]);
  }

  private when(when: DueWhen, days: number | null): string {
    if (days === null) return this.text('SUPPLIER_DUE_NONE');
    if (when === 'OVERDUE') return this.text('SUPPLIER_DUE_SINCE', { days: -days });
    return days === 0 ? this.text('SUPPLIER_DUE_TODAY') : this.text('SUPPLIER_DUE_IN', { days });
  }

  private otherPart(): void {
    if (document.activeElement?.closest('[data-cf-part="due"]')) this.form().focusFirst();
    else this.grid()?.focusFirst();
  }

  private async load(f: Row, query: GridQuery): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const show = (f['show'] as DueShow) ?? 'BILL';
      const advance = show === 'ADVANCE';
      const answer = await this.api.due({
        show, when: advance ? null : (f['when'] as DueWhen) || null, text: typeof f['text'] === 'string' && f['text'].trim() ? f['text'].trim() : null,
        allBranches: !advance && f['allBranches'] === true, page: { index: query.page?.index ?? 0, size: query.page?.size ?? 50 },
      });
      if (mine !== this.request) return;
      this.show.set(show);
      this.answer.set(answer);
      this.error.set(null);
      const id = this.reselect;
      const first = this.first;
      this.reselect = null;
      this.first = false;
      if (first) {
        afterNextRender(() => {
          if (id !== null && this.rows().some((r) => r[this.def().entity.rowKey] === id)) this.grid()?.focusCell(id, 'supplierName');
          else if (!this.grid()?.focusFirst()) this.form().focusFirst();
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

  private readonly text = (code: string, params?: Record<string, unknown>): string => this.messages.resolve(code, params).text;
}
