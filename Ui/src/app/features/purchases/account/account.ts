import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, formatNumber } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { PurchaseApi, SupplierAccount } from '../purchase-api';
import { ACCOUNT_SUPPLIER, ACCOUNT_SUPPLIER_LAYOUT, SUPPLIER_LINES } from '../purchase.defs';

type Row = Record<string, unknown>;

/**
 * What the shop owes one supplier (D27), over all branches. Bills only for now: payments and returns are the next steps, so the page
 * says that what was paid is not in it. The same party's account as a customer stands beside it and is never set off.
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

  readonly initial = signal<Row>({});
  readonly picked = signal<Row>({});
  readonly account = signal<SupplierAccount | null>(null);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly rows = computed<readonly Row[]>(() => (this.account()?.lines ?? []).map((l) => ({
    ...l, doc: l.kind === 'BILL' ? l.docNo : this.text('PURCHASE_ACCOUNT_CANCEL', { no: l.docNo }),
  })));
  readonly view = computed(() => {
    const a = this.account();
    return a && {
      name: `${a.name} (${a.partyCode})`, phone: a.phone, balance: formatNumber(a.balance, 2),
      customer: a.customerBalance ? this.text(a.customerBalance > 0 ? 'SUPPLIER_OWES_US' : 'SUPPLIER_CREDIT', { amount: formatNumber(Math.abs(a.customerBalance), 2) }) : null,
    };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['other']));

  private request = 0;
  private readonly form = viewChild.required<CfForm>('form');
  private readonly grid = viewChild<CfGrid>('grid');

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'other', label: 'SUPPLIER_OTHER', shortcut: inject(CF_KEYMAP).newRecord, enabled: computed(() => !this.loading()), run: () => { this.form().focusField('supplierId'); } },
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
    else this.notice.set(this.text('ACCOUNT_OTHER_BRANCH_DOC', { branch: row['branchName'] }));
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

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
