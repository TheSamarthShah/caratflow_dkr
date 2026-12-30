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
import { PurchaseApi, SupplierReturnList, SupplierReturnRow } from '../purchase-api';
import { RETURNS_FILTER, RETURNS_FILTER_LAYOUT, RETURNS_GRID } from '../return.defs';
import { SupplierListsState } from '../supplier-lists.state';

type Row = Record<string, unknown>;
export const RETURNS_KEYS = { search: 'F9' };

/**
 * This branch's returns to suppliers (D27 step 3). First the ones that still wait for the supplier's credit note, oldest first with their
 * days, or all of a span of days. Enter opens the return, where the note is entered.
 */
@Component({
  selector: 'app-supplier-returns',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './returns.html',
  styleUrl: '../bills/bills.scss',
})
export class SupplierReturns {
  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly state = inject(SupplierListsState);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = RETURNS_KEYS;
  readonly mayReturn = inject(SessionService).can(Permission.purchaseReturn);
  readonly filterEntity = RETURNS_FILTER;
  readonly filterLayout = RETURNS_FILTER_LAYOUT;
  readonly def = RETURNS_GRID;

  private readonly saved = this.state.restore('returns');
  readonly initial = signal<Row>(this.saved?.filters ?? {});
  readonly filter = signal<Row>({});
  private applied: Row = this.saved?.filters ?? { show: 'WAITING' };
  private readonly answer = signal<SupplierReturnList | null>(null);
  readonly waiting = signal(this.applied['show'] !== 'ALL');
  readonly rows = computed<readonly Row[]>(() => (this.answer()?.rows ?? []).map((r) => ({ ...r, creditNote: this.noteOf(r), marks: this.marksOf(r) })));
  readonly sums = computed(() => {
    const a = this.answer();
    return a && {
      days: this.waiting() ? null : `${formatDateOnly(a.from)} – ${formatDateOnly(a.to)}`,
      waiting: this.text('RETURNS_WAITING_SUM', { count: a.waiting, amount: money(a.waitingAmount) }),
    };
  });
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['search', 'newReturn']));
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
      { id: 'newReturn', label: 'RETURN_TITLE', shortcut: this.cfKeys.newRecord, enabled: signal(this.mayReturn), run: () => { void this.router.navigate(['/purchases/return']); } },
    ], { destroyRef });
    destroyRef.onDestroy(() => {
      this.request++;
      this.state.save('returns', { filters: this.applied, query: null, openedId: this.openedId });
    });
    void this.load(true);
  }

  open(row: Row): void {
    this.openedId = Number(row['id']);
    void this.router.navigate(['/purchases/returns', this.openedId]);
  }

  async search(): Promise<void> {
    const form = this.form();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    this.applied = { ...this.filter() };
    await this.load(false);
  }

  private noteOf(r: SupplierReturnRow): string {
    if (r.waits) return this.text(r.isConfirmation ? 'RETURNS_WAIT_CONFIRM' : 'RETURNS_WAIT_NOTE');
    return r.noteTotal === null ? '' : [r.noteNo, r.noteDate && formatDateOnly(r.noteDate), `₹${money(r.noteTotal)}`].filter(Boolean).join(' · ');
  }

  private marksOf(r: SupplierReturnRow): string {
    return r.correctsNo ? this.text('SUPPLIER_TAKES_BACK', { no: r.correctsNo }) : r.correctedByNo ? this.text('SUPPLIER_TAKEN_BACK_BY', { no: r.correctedByNo }) : '';
  }

  private async load(first: boolean): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    const f = this.applied;
    const all = f['show'] === 'ALL';
    try {
      // A hidden box may still hold what was typed before: it is not sent.
      const answer = await this.api.returns({
        show: all ? 'ALL' : 'WAITING', from: all ? (f['from'] as string) || null : null, to: all ? (f['to'] as string) || null : null, supplierId: (f['supplierId'] as number) || null,
      });
      if (mine !== this.request) return;
      this.waiting.set(!all);
      this.answer.set(answer);
      this.error.set(null);
      const id = this.reselect;
      this.reselect = null;
      if (first) {
        afterNextRender(() => {
          if (id !== null && answer.rows.some((r) => r.id === id)) this.grid()?.focusCell(id, 'returnNo');
          else if (!this.grid()?.focusFirst()) this.form()?.focusFirst();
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
