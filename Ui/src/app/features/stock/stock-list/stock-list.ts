import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, formatNumber, GridQuery } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfGrid } from '@cf/ui/grid';
import { capEntityAccess } from '@cf/ui/templates';
import { firstValueFrom } from 'rxjs';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { apiResponseOf } from '../../../core/data/api-error';
import { ApiService } from '../../../core/services/api.service';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { STOCK_GRID } from './stock-list.grid';

type Row = Record<string, unknown>;

/** One purity's totals over every tag matching the filters (C# PurityStockTotal). */
interface PurityTotal {
  purityId: number;
  purityCode: string;
  purityName: string;
  metalType: string;
  pieces: number;
  grossWt: number;
  netWt: number;
  fineWt: number;
}

interface StockListResponse {
  rows: Row[];
  byPurity: PurityTotal[];
}

/**
 * Stock list: a server-mode cf-grid plus a strip of totals per purity. A hand-built template (not a JSON
 * master) because of that strip: fine weight only adds up within one purity, so there is no single total.
 * The totals cover every tag matching the filters, not just the page, and come with the page in one call.
 */
@Component({
  selector: 'app-stock-list',
  imports: [CfBanner, CfGrid, MatIcon, MsgPipe],
  templateUrl: './stock-list.html',
  styleUrl: './stock-list.scss',
})
export class StockList {
  private readonly api = inject(ApiService);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly session = inject(SessionService);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  private readonly injector = inject(Injector);
  private readonly grid = viewChild.required(CfGrid);

  readonly canEdit = this.session.can(Permission.stockEdit);
  readonly def = this.session.can(Permission.stockViewCost)
    ? STOCK_GRID
    : { ...STOCK_GRID, entity: capEntityAccess(STOCK_GRID.entity, { costAmount: 'hidden' }, false) };

  /** In-stock pieces by default: what the counter can sell. Clear the status filter to see sold / removed. */
  readonly query = signal<GridQuery>({
    sort: [], match: 'all', page: { index: 0, size: 50 },
    filters: { status: { op: 'eq', value: 'IN_STOCK' } },
  });
  readonly rows = signal<readonly Row[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  /** Why the list could not be loaded, when no toast or dialog says it. The old rows stay. */
  readonly error = signal<string | null>(null);
  private readonly byPurity = signal<readonly PurityTotal[]>([]);
  /** Strip figures formatted en-IN, weights to 3 decimals. */
  readonly purityTotals = computed(() => this.byPurity().map((p) => ({
    ...p,
    gross: formatNumber(p.grossWt, 3),
    net: formatNumber(p.netWt, 3),
    fine: formatNumber(p.fineWt, 3),
  })));

  /** Answers can arrive out of order (fast typing in a filter): only the latest request may fill the grid. */
  private request = 0;
  /** The list has no rows when the screen opens, so the cursor goes to the first row after the FIRST answer only. */
  private firstLoad = true;

  constructor() {
    this.registry.register([
      {
        id: 'newTag', label: 'TAG_NEW', enabled: computed(() => this.canEdit), shortcut: this.keys.newRecord,
        run: () => { void this.router.navigate(['/stock/tag/new']); },
      },
      { id: 'reload', label: 'STOCK_RELOAD', enabled: computed(() => !this.loading()), run: () => void this.load(this.query()) },
    ], { destroyRef: inject(DestroyRef) });

    effect(() => {
      const query = this.query();
      untracked(() => void this.load(query));
    });
  }

  open(row: Row) {
    void this.router.navigate(['/stock/tag', row['id']]);
  }

  /** "Gross: This value is not valid." for `filters.grossWt`. */
  private refusal(error: unknown): string {
    const messages = apiResponseOf(error)?.messages ?? [];
    if (!messages.length) return this.messages.resolve('CF_LOAD_FAILED').text;
    return messages.map((m) => {
      const field = this.def.entity.fields.find((f) => m.field === `filters.${f.name}`);
      return field ? `${this.messages.resolve(field.label).text}: ${m.text}` : m.text;
    }).join(' ');
  }

  private async load(query: GridQuery) {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const res = await firstValueFrom(this.api.post<StockListResponse>('stock/tags/list', query));
      if (mine !== this.request) return;
      this.rows.set(res.data?.rows ?? []);
      this.byPurity.set(res.data?.byPurity ?? []);
      this.total.set(res.pagination?.totalCount ?? 0);
      this.error.set(null);
      if (this.firstLoad) this.focusFirstRow();
    } catch (error) {
      // A toast or dialog already said why, except for an INLINE message: a filter the server refused.
      if (mine === this.request) this.error.set(this.messages.wasShown(error) ? null : this.refusal(error));
    } finally {
      if (mine === this.request) {
        this.loading.set(false);
        this.firstLoad = false;
      }
    }
  }

  /** Never after a sort, filter or page change, and never if the user already put the focus somewhere. */
  private focusFirstRow() {
    afterNextRender(() => {
      const active = document.activeElement;
      if (this.rows().length && (!active || active === document.body)) this.grid().focusFirst();
    }, { injector: this.injector });
  }
}
