import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, FieldMessage, GridQuery } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { firstValueFrom } from 'rxjs';
import { apiResponseOf } from '../../../core/data/api-error';
import { ApiService } from '../../../core/services/api.service';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { EstimateStatus } from '../estimate/estimate-model';
import { ESTIMATES_FILTER_LAYOUT, ESTIMATES_FILTERS, ESTIMATES_GRID } from './estimates.defs';
import { EstimatesState } from './estimates.state';

type Row = Record<string, unknown>;

/** C# EstimateListItem. `piecesBilled`: on any posted bill; `removedTags`: taken out of stock without a sale. */
export interface EstimateRow {
  id: number;
  estimateNo: string;
  estimateDate: string;
  validUntil: string;
  custName: string | null;
  custPhone: string | null;
  netPayable: number;
  status: EstimateStatus;
  pieces: number;
  piecesBilled: number;
  billNos: string | null;
  removedTags: string | null;
  createdBy: string;
}

/** C# EstimateListResponse, with the dates the server used. */
export interface EstimatesResponse { rows: EstimateRow[]; from: string | null; to: string | null; allDates: boolean }

const FIRST_PAGE: GridQuery = { sort: [], filters: {}, match: 'all', page: { index: 0, size: 50 } };

/**
 * Estimates of this branch (D19), built like the posted bills list. The "never billed" filter is the owner's: pieces
 * shown to a customer that never came onto a bill, and those that left the stock without one (column "Check").
 */
@Component({
  selector: 'app-estimates',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MatIcon, MsgPipe],
  templateUrl: './estimates.html',
  styleUrl: './estimates.scss',
})
export class Estimates {
  private readonly api = inject(ApiService);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly state = inject(EstimatesState);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly clearKey = 'Alt+C';

  readonly filterEntity = ESTIMATES_FILTERS;
  readonly filterLayout = ESTIMATES_FILTER_LAYOUT;
  readonly def = ESTIMATES_GRID;

  private readonly saved = this.state.restore();
  /** Set once from the saved filters, so typing never fights it. */
  readonly filterInitial = signal<Row>(this.saved?.filters ?? {});
  readonly filterValue = signal<Row>({});
  /** What the rows were asked for. Search copies the form here; paging and sorting keep it. */
  readonly applied = signal<Row>(this.saved?.filters ?? {});
  readonly query = signal<GridQuery>(this.saved?.query ?? FIRST_PAGE);
  readonly filterMessages = signal<readonly FieldMessage[]>([]);

  readonly rows = signal<readonly Row[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  private readonly answer = signal<EstimatesResponse | null>(null);

  /** The server's days, not this PC's clock. */
  readonly range = computed(() => {
    const a = this.answer();
    if (!a) return null;
    if (a.allDates || !a.from || !a.to) return this.messages.resolve('ESTIMATES_ALL_DATES').text;
    return a.from === a.to ? formatDateOnly(a.from) : `${formatDateOnly(a.from)} – ${formatDateOnly(a.to)}`;
  });

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['search', 'clear']));
  readonly status = computed(() => [this.messages.resolve('CF_RECORD_COUNT', { count: this.total() }).text]);

  readonly form = viewChild.required<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');
  /** Only the latest request may fill the screen. */
  private request = 0;
  private reselect: number | null = this.saved?.openedId ?? null;
  private openedId: number | null = null;

  constructor() {
    const destroyRef = inject(DestroyRef);
    const idle = computed(() => !this.loading());
    this.registry.register([
      { id: 'search', label: 'BILLS_SEARCH', shortcut: this.keys.run, enabled: idle, run: () => this.search() },
      { id: 'clear', label: 'BILLS_CLEAR', shortcut: this.clearKey, enabled: idle, run: () => this.clear() },
      { id: 'reload', label: 'BILLS_RELOAD', enabled: idle, run: () => void this.load(this.applied(), this.query()) },
    ], { destroyRef });
    destroyRef.onDestroy(() => {
      this.request++;
      this.state.save({ filters: this.applied(), query: this.query(), openedId: this.openedId });
    });
    effect(() => {
      const filters = this.applied();
      const query = this.query();
      untracked(() => void this.load(filters, query));
    });
    if (this.reselect === null) afterNextRender(() => this.form().focusFirst());
  }

  async search(): Promise<void> {
    if (!(await this.form().flush())) return;
    if (!this.form().submit()) {
      this.form().focusFirstError();
      return;
    }
    this.apply({ ...this.filterValue() });
  }

  clear(): void {
    this.filterInitial.set({});
    this.filterMessages.set([]);
    this.apply({});
    afterNextRender(() => this.form().focusField('number'), { injector: this.injector });
  }

  open(row: Row): void {
    this.openedId = Number(row['id']);
    void this.router.navigate(['/sales/estimate', row['id']]);
  }

  private apply(filters: Row) {
    this.applied.set(filters);
    this.query.update((q) => ({ ...q, page: q.page ? { ...q.page, index: 0 } : q.page }));
  }

  private async load(filters: Row, query: GridQuery) {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const res = await firstValueFrom(this.api.post<EstimatesResponse>('sales/estimates/list', { ...filters, sort: query.sort, page: query.page }));
      if (mine !== this.request) return;
      this.answer.set(res.data ?? null);
      this.rows.set((res.data?.rows ?? []).map((r) => ({
        ...r,
        billed: this.messages.resolve('ESTIMATES_N_OF_M', { n: r.piecesBilled, m: r.pieces }).text,
        note: r.removedTags ? this.messages.resolve('ESTIMATES_REMOVED', { tags: r.removedTags }).text : '',
      })));
      this.total.set(res.pagination?.totalCount ?? 0);
      this.error.set(null);
      this.filterMessages.set([]);
      this.selectAgain();
    } catch (error) {
      if (mine !== this.request) return;
      this.reselect = null;
      const messages = apiResponseOf(error)?.messages ?? [];
      const inline = messages.filter((m) => m.displayType === 'INLINE' && m.field);
      const rest = messages.filter((m) => !inline.includes(m));
      this.filterMessages.set(inline);
      // A toast or dialog already said why; a refused filter shows under its field. Anything else: the banner.
      if (this.messages.wasShown(error) || (inline.length && !rest.length)) this.error.set(null);
      else this.error.set(rest.length ? rest.map((m) => m.text).join(' ') : this.messages.resolve('CF_LOAD_FAILED').text);
      if (inline.length) afterNextRender(() => this.form().focusFirstError(), { injector: this.injector });
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  /** Back from an estimate: the cursor on it again if it is still on this page. */
  private selectAgain(): void {
    const id = this.reselect;
    this.reselect = null;
    if (id === null || !this.rows().some((r) => r['id'] === id)) return;
    afterNextRender(() => this.grid()?.focusCell(id, 'estimateNo'), { injector: this.injector });
  }
}
