import { afterNextRender, Component, computed, DestroyRef, inject, Injector, signal, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { PurchaseApi, PurchaseBill } from '../purchase-api';
import { PURCHASE_FILTER, PURCHASE_FILTER_LAYOUT, PURCHASES_GRID } from '../purchase.defs';

type Row = Record<string, unknown>;
export const PURCHASES_KEYS = { search: 'F9' };

/** Suppliers' bills (D27). It opens with those that still have pieces without a tag, the oldest first, whatever the day. */
@Component({
  selector: 'app-purchase-bills',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './bills.html',
  styleUrl: './bills.scss',
})
export class PurchaseBills {
  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly canEdit = inject(SessionService).can(Permission.purchaseEdit);
  readonly filterEntity = PURCHASE_FILTER;
  readonly filterLayout = PURCHASE_FILTER_LAYOUT;
  readonly def = PURCHASES_GRID;

  readonly filter = signal<Row>({});
  private readonly bills = signal<readonly PurchaseBill[]>([]);
  readonly rows = computed<readonly Row[]>(() => this.bills().map((b) => ({
    ...b, left: b.cancelledOn ? 0 : b.pieces - b.taggedPieces - b.closedPieces,
    marks: b.cancelledOn ? this.text('PURCHASE_CANCELLED_MARK') : b.closedPieces ? this.text('PURCHASE_CLOSED_MARK', { pieces: b.closedPieces }) : '',
  })));
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['search', 'newBill']));
  readonly status = computed(() => [this.text('CF_RECORD_COUNT', { count: this.rows().length })]);
  private readonly form = viewChild<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');
  private request = 0;

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'search', label: 'CASH_SEARCH', shortcut: PURCHASES_KEYS.search, enabled: computed(() => !this.loading()), run: () => this.search() },
      { id: 'newBill', label: 'PURCHASE_NEW', shortcut: this.cfKeys.newRecord, enabled: signal(this.canEdit), run: () => { void this.router.navigate(['/purchases/new']); } },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    void this.load(true);
  }

  open(row: Row): void {
    void this.router.navigate(['/purchases', row['id']]);
  }

  async search(): Promise<void> {
    const form = this.form();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    await this.load(false);
  }

  private async load(first: boolean): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const f = this.filter();
      const answer = await this.api.list({ show: (f['show'] as 'OPEN' | 'ALL') ?? 'OPEN', from: (f['from'] as string) || null, to: (f['to'] as string) || null });
      if (mine !== this.request) return;
      this.bills.set(answer.bills);
      this.error.set(null);
      if (first) afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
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
