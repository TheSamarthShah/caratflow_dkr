import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  inject,
  Injector,
  input,
  linkedSignal,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { keyHints, ScreenAction, ScreenActionRegistry } from '@cf/ui/actions';
import {
  CF_ERROR_LOGGER,
  CF_KEYMAP,
  CF_TEXT_RESOLVER,
  CfScreenTemplate,
  EntityDef,
  FieldMessage,
  GridDef,
  GridQuery,
  ReportScreenConfig,
} from '@cf/ui/core';
import { CfErrorSummary } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid, GridTotals } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfTextPipe } from '@cf/ui/text';
import { CfReportSource, CfTemplateRegistry } from '../registry';

type Row = Record<string, unknown>;

const DEFAULT_PAGE_SIZES = [50, 100, 200];

/**
 * JSON-configured REPORT template (docs/cf-ui-design.md §6 Templates): filter form + read-only grid +
 * server totals. Run (Ctrl+Enter / F9) takes the filters as they are now; paging and sorting ask the
 * source again with those SAME filters, so the rows always match what the totals were computed for.
 */
@Component({
  selector: 'cf-report-screen',
  imports: [CfForm, CfGrid, CfErrorSummary, CfStatusBar, CfTextPipe, MatIcon],
  templateUrl: './cf-report-screen.html',
  styleUrl: './cf-report-screen.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'cf-report', '[attr.data-cf-screen]': 'config().id' },
})
export class CfReportScreen implements CfScreenTemplate {
  readonly config = input.required<ReportScreenConfig>();
  readonly filterEntity = input.required<EntityDef>();
  readonly entity = input.required<EntityDef>();

  private readonly templates = inject(CfTemplateRegistry);
  protected readonly registry = inject(ScreenActionRegistry);
  protected readonly keymap = inject(CF_KEYMAP);
  private readonly text = inject(CF_TEXT_RESOLVER);
  private readonly logError = inject(CF_ERROR_LOGGER);
  private readonly injector = inject(Injector);

  private readonly source = computed<CfReportSource>(() => this.templates.reportSource(this.config().dataSource));
  private readonly pageSizes = computed(() => this.config().pageSizes ?? DEFAULT_PAGE_SIZES);
  protected readonly gridDef = computed<GridDef>(() => ({
    entity: this.entity(),
    columns: this.config().columns,
    data: 'server',
    paging: { sizes: this.pageSizes() },
    totals: this.config().columns.some((c) => !!c.summary),
  }));
  /** Resets to the first page of the default size when the config changes (linkedSignal). */
  protected readonly query = linkedSignal<GridQuery>(() => ({
    sort: [], filters: {}, match: 'all', page: { index: 0, size: this.pageSizes()[0] },
  }));

  /** Filter form: mode Add, so each filter field starts from its `defaults.add`. */
  protected readonly filterInitial = signal<Row>({});
  protected readonly filterValue = signal<Row>({});
  /** Filters of the last Run; null until the first one. Paging re-uses these, not the half-edited form. */
  private readonly applied = signal<Row | null>(null);

  protected readonly rows = signal<Row[]>([]);
  protected readonly total = signal(0);
  protected readonly totals = signal<GridTotals | undefined>(undefined);
  protected readonly loading = signal(false);
  protected readonly messages = signal<readonly string[]>([]);
  /** INLINE server messages of a rejected run, shown under their filter field. */
  protected readonly filterMessages = signal<readonly FieldMessage[]>([]);
  protected readonly hasRun = computed(() => this.applied() !== null);
  private request = 0;
  /** Only a Run moves focus to the results; paging keeps focus on the paginator. */
  private focusAfterFetch = false;

  private readonly filters = viewChild.required<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');

  private readonly actionList: ScreenAction[] = [
    {
      id: 'run',
      label: 'CF_ACTION_RUN',
      shortcut: this.keymap.run,
      enabled: computed(() => !this.loading()),
      run: () => this.run(),
    },
  ];
  /** CfScreenTemplate: action ids an AI agent may see. */
  readonly actions = this.actionList.map((a) => a.id);
  protected readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['run']));
  protected readonly status = computed(() => (this.hasRun() ? [this.text('CF_RECORD_COUNT', { count: this.total() })] : []));

  constructor() {
    this.registry.register(this.actionList, { destroyRef: inject(DestroyRef) });
    afterNextRender(() => {
      if (this.config().autoRun) void this.run();
      else this.filters().focusFirst();
    });
    effect(() => {
      const filters = this.applied();
      const query = this.query();
      const source = this.source();
      if (filters) untracked(() => void this.fetch(source, filters, query));
    });
  }

  describe(): unknown {
    return {
      screen: this.config().id,
      kind: 'report',
      filters: this.filters().describe(),
      applied: this.applied(),
      total: this.total(),
      totals: this.totals() ?? null,
      actions: this.actions,
    };
  }

  /** Enter past the last filter field runs the report. */
  protected filtersDone(): void {
    void this.run();
  }

  private async run(): Promise<void> {
    // Typed lookup text in a filter is resolved first (a customer typed, never picked, must not be ignored).
    if (!(await this.filters().flush())) return;
    if (!this.filters().submit()) {
      this.filters().focusFirst();
      return;
    }
    this.focusAfterFetch = true;
    // Both writes happen in one tick, so the effect above fetches ONCE, from the first page.
    this.applied.set({ ...this.filterValue() });
    this.query.update((q) => ({ ...q, page: q.page ? { ...q.page, index: 0 } : null }));
  }

  private async fetch(source: CfReportSource, filters: Row, query: GridQuery): Promise<void> {
    const request = ++this.request;
    this.loading.set(true);
    this.messages.set([]);
    this.filterMessages.set([]);
    try {
      const result = await source.run(filters, query);
      if (request !== this.request) return; // an older, slower answer never overwrites a newer one
      if (result.ok === false) {
        this.reject(result.messages);
        return;
      }
      this.rows.set(result.rows);
      this.total.set(result.total);
      this.totals.set(result.totals);
      if (this.focusAfterFetch && result.rows.length) this.focusResults();
      this.focusAfterFetch = false;
    } catch (error) {
      if (request !== this.request) return;
      this.logError(error, `cf-report-screen ${this.config().id}: run`);
      this.messages.set([this.text('CF_LOAD_FAILED')]);
    } finally {
      if (request === this.request) this.loading.set(false);
    }
  }

  /** INLINE messages with a field go under that filter; everything else to the summary. Focus goes back to fix it. */
  private reject(messages: readonly FieldMessage[]): void {
    const inline = messages.filter((m) => m.displayType === 'INLINE' && m.field);
    this.filterMessages.set(inline);
    this.messages.set(messages.filter((m) => !inline.includes(m)).map((m) => m.text));
    this.rows.set([]);
    this.total.set(0);
    this.totals.set(undefined);
    this.focusAfterFetch = false;
    afterNextRender(() => this.filters().focusFirstError() || this.filters().focusFirst(), { injector: this.injector });
  }

  /** Results panel: focus the grid after a run with rows (the keyboard user reads on with arrows). */
  private focusResults(): void {
    afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
  }
}
