import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, GridQuery } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { OwingAnswer, UdhaarApi } from '../udhaar-api';
import { CREDIT_GRID, OWING_FILTER_LAYOUT, OWING_FILTERS, OWING_GRID } from '../udhaar.defs';
import { money } from '../udhaar-text';
import { OwingState } from './owing.state';

type Row = Record<string, unknown>;
const FIRST_PAGE: GridQuery = { sort: [], filters: {}, match: 'all', page: { index: 0, size: 50 } };

/**
 * Everyone who owes the shop money, or whose credit the shop holds, oldest first (D24): for OWNER, ADMIN, MANAGER and AUDITOR, because it is the shop's
 * whole customer list with phone numbers. Enter opens the account; the list keeps its place for the way back.
 */
@Component({
  selector: 'app-owing',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MatIcon, MsgPipe],
  templateUrl: './owing.html',
  styleUrl: './owing.scss',
})
export class Owing {
  private readonly api = inject(UdhaarApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly state = inject(OwingState);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly clearKey = 'Alt+C';

  readonly filterEntity = OWING_FILTERS;
  readonly filterLayout = OWING_FILTER_LAYOUT;

  private readonly saved = this.state.restore();
  readonly filterInitial = signal<Row>(this.saved?.filters ?? {});
  readonly filterValue = signal<Row>({});
  readonly applied = signal<Row>(this.saved?.filters ?? {});
  readonly query = signal<GridQuery>(this.saved?.query ?? FIRST_PAGE);
  readonly answer = signal<OwingAnswer | null>(null);
  /** Which list the answer on the screen is, so its headings never change before its rows do. */
  readonly credit = signal(this.saved?.filters['side'] === 'CREDIT');
  readonly def = computed(() => (this.credit() ? CREDIT_GRID : OWING_GRID));
  readonly rows = computed<readonly Row[]>(() => (this.answer()?.rows ?? []).map((r) => ({ ...r })));
  readonly sum = computed(() => {
    const a = this.answer();
    return a && { customers: a.customers, total: money(a.total), day: formatDateOnly(a.today) };
  });
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['search', 'clear']));

  private readonly form = viewChild.required<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');
  private request = 0;
  private reselect: number | null = this.saved?.openedId ?? null;
  private openedId: number | null = null;

  constructor() {
    const destroyRef = inject(DestroyRef);
    const idle = computed(() => !this.loading());
    this.registry.register([
      { id: 'search', label: 'BILLS_SEARCH', shortcut: this.keys.run, enabled: idle, run: () => this.search() },
      { id: 'clear', label: 'BILLS_CLEAR', shortcut: this.clearKey, enabled: idle, run: () => this.clear() },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', shortcut: this.keys.nextPart, enabled: signal(true), run: () => this.otherPart() },
      { id: 'prevPart', label: 'ACTION_PREV_PART', shortcut: this.keys.prevPart, enabled: signal(true), run: () => this.otherPart() },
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
    if (!this.form().submit()) return void this.form().focusFirstError();
    this.apply({ ...this.filterValue() });
  }

  clear(): void {
    this.filterInitial.set({});
    this.apply({});
    afterNextRender(() => this.form().focusFirst(), { injector: this.injector });
  }

  open(row: Row): void {
    this.openedId = Number(row['partyId']);
    void this.router.navigate(['/udhaar/account', this.openedId]);
  }

  private apply(filters: Row): void {
    this.applied.set(filters);
    this.query.update((q) => ({ ...q, page: q.page ? { ...q.page, index: 0 } : q.page }));
  }

  private otherPart(): void {
    if (document.activeElement?.closest('[data-cf-part="owing"]')) this.form().focusFirst();
    else this.grid()?.focusFirst();
  }

  private async load(filters: Row, query: GridQuery): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const text = typeof filters['text'] === 'string' && filters['text'].trim() ? filters['text'].trim() : null;
      const credit = filters['side'] === 'CREDIT';
      const answer = await this.api.owing({
        credit, text, minDays: (filters['minDays'] as number | null | undefined) ?? null, page: { index: query.page?.index ?? 0, size: query.page?.size ?? 50 },
      });
      if (mine !== this.request) return;
      this.credit.set(credit);
      this.answer.set(answer);
      this.error.set(null);
      const id = this.reselect;
      this.reselect = null;
      if (id !== null && answer.rows.some((r) => r.partyId === id)) afterNextRender(() => this.grid()?.focusCell(id, 'name'), { injector: this.injector });
    } catch (error) {
      if (mine !== this.request) return;
      const failure = failureOf(error);
      this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.messages.resolve('CF_LOAD_FAILED').text));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }
}
