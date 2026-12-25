import {
  afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, signal, untracked, viewChild,
} from '@angular/core';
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
import { LabelApi, LabelCheck } from '../label/label-api';
import { LabelPrinting } from '../label/label-printing';
import { STOCK_GRID } from './stock-list.grid';

export const LABEL_KEYS = { print: 'Ctrl+P', reprints: 'Alt+I' };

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

  // ---- labels (D26)
  readonly labelKeys = LABEL_KEYS;
  /** The open label panel. `check` null: still being counted. */
  readonly labels = signal<{ reprints: boolean; check: LabelCheck | null } | null>(null);
  readonly labelError = signal<string | null>(null);
  readonly labelsDone = signal<string | null>(null);
  /** "First …, last …": stays until the next print, because it is needed while the filter is being set. */
  readonly labelsRange = signal<string | null>(null);
  readonly labelsBusy = signal(false);
  readonly labelView = computed(() => {
    const p = this.labels();
    const c = p?.check;
    if (!c) return null;
    const all = c.without + (p.reprints ? c.with : 0);
    // Pieces without a label come in portions, because the next print leaves out what this one printed. With reprints there
    // is no such next portion, so the list must be made shorter first.
    const tooMany = p.reprints && all > c.max;
    return { ...c, now: tooMany ? 0 : c.items.length, later: tooMany ? 0 : all - c.items.length, tooMany, reprints: p.reprints };
  });
  private readonly labelPanel = viewChild<ElementRef<HTMLElement>>('labelPanel');
  private readonly labelApi = inject(LabelApi);
  private readonly labelPrinting = inject(LabelPrinting);
  /** Raised for every count asked for, and when the panel closes: a late answer is dropped. */
  private labelRequest = 0;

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
      // Only for who may print a label: for everyone else Ctrl+P stays the browser's own.
      ...(this.canEdit ? [
        // The first Ctrl+P shows how many, the second prints. releaseFirst: a held key never does both.
        { id: 'printLabels', label: 'LABEL_PRINT', shortcut: LABEL_KEYS.print, releaseFirst: true, enabled: computed(() => !this.labelsBusy()),
          run: () => (this.labels() ? this.printLabels() : this.openLabels(false)) },
        { id: 'labelReprints', label: 'LABEL_WITH_REPRINTS', shortcut: LABEL_KEYS.reprints, enabled: computed(() => !!this.labelView() && !this.labelsBusy()),
          run: () => this.openLabels(!this.labels()!.reprints) },
        { id: 'closeLabels', label: 'ACTION_CANCEL', shortcut: this.keys.cancel, enabled: computed(() => !!this.labels() && !this.labelsBusy()),
          run: () => this.closeLabels() },
      ] : []),
      { id: 'reload', label: 'STOCK_RELOAD', enabled: computed(() => !this.loading()), run: () => void this.load(this.query()) },
    ], { destroyRef: inject(DestroyRef) });

    effect(() => {
      const query = this.query();
      untracked(() => {
        this.dropLabels(); // the number in the panel was for the old filter
        void this.load(query);
      });
    });
    inject(DestroyRef).onDestroy(() => this.labelRequest++);
  }

  // ---- labels (D26)

  private async openLabels(reprints: boolean) {
    const mine = ++this.labelRequest;
    this.labelsDone.set(null);
    this.labelError.set(null);
    this.labels.set({ reprints, check: null });
    afterNextRender(() => this.labelPanel()?.nativeElement.focus(), { injector: this.injector });
    try {
      const check = await this.labelApi.check(this.query(), reprints);
      if (mine === this.labelRequest) this.labels.set({ reprints, check });
    } catch (error) {
      if (mine !== this.labelRequest) return;
      this.labels.set(null);
      this.labelError.set(this.labelPrinting.failureText(error, 'LABEL_CHECK_FAILED'));
    }
  }

  private async printLabels() {
    const view = this.labelView();
    if (!view?.now) return;
    const mine = this.labelRequest;
    this.labelsBusy.set(true);
    this.labelError.set(null);
    // Which labels these were, and how to go on when only some of them are there: the roll stopped, or the answer got lost.
    const range = view.now > 1
      ? this.messages.resolve('LABELS_RANGE', { first: view.firstTagNo, last: view.lastTagNo, key: LABEL_KEYS.print, reprints: LABEL_KEYS.reprints }).text
      : '';
    this.labelsRange.set(null);
    try {
      const result = await this.labelPrinting.print(view.items, () => mine === this.labelRequest);
      if (mine !== this.labelRequest) return;
      if (result.kind === 'printed') {
        this.labelsDone.set([
          this.messages.resolve('LABELS_OPENED', { n: result.answer.labels.length }).text,
          view.later ? this.messages.resolve('LABELS_LATER', { n: view.later, key: LABEL_KEYS.print }).text : '',
        ].filter(Boolean).join(' '));
        this.labelsRange.set(range);
      } else {
        // Nothing was printed. The panel closes, so the next Ctrl+P counts again instead of repeating an old list.
        this.labelError.set(result.text);
        if (result.maybeCounted) this.labelsRange.set(range);
      }
      this.closeLabels();
    } finally {
      this.labelsBusy.set(false);
    }
  }

  private closeLabels() {
    this.dropLabels();
    this.grid().focusFirst();
  }

  private dropLabels() {
    this.labelRequest++;
    this.labels.set(null);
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
