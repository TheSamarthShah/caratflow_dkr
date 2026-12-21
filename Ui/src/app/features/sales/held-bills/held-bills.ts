import { afterNextRender, Component, DestroyRef, effect, ElementRef, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialogClose, MatDialogRef } from '@angular/material/dialog';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, GridDef, GridQuery } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfGrid } from '@cf/ui/grid';
import { CfConfirm } from '@cf/ui/templates';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { Row } from '../bill/bill-model';
import { failureOf, SalesApi, serverErrorText } from '../sales-api';

export interface HeldBillsData {
  /** The bill on the screen behind: it can't be deleted from here. */
  currentId: number | null;
  canDelete: boolean;
}

const HELD_GRID: GridDef = {
  entity: {
    name: 'HELD_TITLE',
    rowKey: 'id',
    fields: [
      { name: 'id', label: 'BILL_LINE', type: 'number', key: 'auto' },
      { name: 'custName', label: 'HELD_CUSTOMER', type: 'text' },
      { name: 'custPhone', label: 'BILL_CUST_PHONE', type: 'text' },
      { name: 'items', label: 'HELD_ITEMS', type: 'number', scale: 0 },
      { name: 'netPayable', label: 'BILL_AMOUNT', type: 'number', scale: 2 },
      { name: 'updatedAt', label: 'HELD_TIME', type: 'datetime' },
      { name: 'updatedBy', label: 'HELD_BY', type: 'text' },
    ],
  },
  data: 'server',
  paging: { sizes: [25, 50] },
  columns: [
    { field: 'custName', width: 200 }, { field: 'custPhone' }, { field: 'items', sortable: false, filterable: false },
    { field: 'netPayable' }, { field: 'updatedAt' }, { field: 'updatedBy' },
  ],
};

/** Held bills of this branch, last saved first. Enter opens one (closes with its id), Ctrl+Delete deletes, Esc closes. */
@Component({
  selector: 'app-held-bills',
  imports: [CfGrid, CfBanner, MatDialogClose, MsgPipe],
  templateUrl: './held-bills.html',
  styleUrl: './held-bills.scss',
})
export class HeldBills {
  readonly data = inject<HeldBillsData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<HeldBills, number>>(MatDialogRef);
  private readonly api = inject(SalesApi);
  private readonly confirm = inject(CfConfirm);
  private readonly messages = inject(MessageService);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly keys = inject(CF_KEYMAP);

  readonly def = HELD_GRID;
  readonly query = signal<GridQuery>({ sort: [], filters: {}, match: 'all', page: { index: 0, size: 25 } });
  readonly rows = signal<readonly Row[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  /** The last answer to a list request was a list: the counter may trust that a bill missing here isn't held. */
  readonly listed = signal(false);
  private readonly grid = viewChild.required(CfGrid);
  /** Only the latest list request may fill the grid. */
  private request = 0;

  constructor() {
    // A modal scope: F9 or F10 must not reach the bill behind this dialog.
    inject(ScreenActionRegistry).register([
      {
        id: 'deleteHeld', label: 'HELD_DELETE', shortcut: this.keys.deleteRow, enabled: signal(this.data.canDelete),
        run: () => this.remove(),
      },
    ], { modal: true, destroyRef: inject(DestroyRef) });
    effect(() => {
      const query = this.query();
      untracked(() => void this.load(query));
    });
  }

  open(row: Row) {
    this.ref.close(row['id'] as number);
  }

  /** Deletes the row the cursor is in. Asks first; the version makes the server refuse a bill someone just changed. */
  async remove() {
    const cell = this.host.nativeElement.ownerDocument.activeElement?.closest<HTMLElement>('[data-cf-row]');
    const row = this.rows().find((r) => String(r['id']) === cell?.dataset['cfRow']);
    if (!row) return;
    this.error.set(null);
    if (row['id'] === this.data.currentId) {
      this.error.set(this.messages.resolve('HELD_IS_OPEN').text);
      return;
    }
    const sure = await this.confirm.ask({
      title: 'HELD_DELETE_TITLE', message: 'HELD_DELETE_MESSAGE', confirm: 'HELD_DELETE', cancel: 'HELD_KEEP', danger: true,
    });
    if (!sure) return;
    try {
      await this.api.deleteDraft(row['id'] as number, row['rowVersion'] as number);
    } catch (error) {
      this.fail(error);
    }
    await this.load(this.query()); // also after a failure: the list then shows what is really there
  }

  private async load(query: GridQuery) {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const { rows, total } = await this.api.drafts(query);
      if (mine !== this.request) return;
      const walkIn = this.messages.resolve('BILL_WALK_IN').text;
      this.rows.set(rows.map((r) => ({ ...r, custName: r.custName ?? walkIn })));
      this.total.set(total);
      this.listed.set(true);
      afterNextRender(() => this.grid().focusFirst(), { injector: this.injector });
    } catch (error) {
      if (mine !== this.request) return;
      this.listed.set(false);
      this.fail(error);
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  private fail(error: unknown) {
    const f = failureOf(error);
    this.error.set(f.unknown ? (serverErrorText(f) ?? this.messages.resolve('BILL_NO_ANSWER').text) : f.messages.map((m) => m.text).join(' '));
  }
}
