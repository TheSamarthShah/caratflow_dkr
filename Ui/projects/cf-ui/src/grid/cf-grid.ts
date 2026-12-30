import { CdkTrapFocus } from '@angular/cdk/a11y';
import { NgComponentOutlet } from '@angular/common';
import {
  afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, input, model, output,
  PendingTasks, signal, Type, viewChild,
} from '@angular/core';
import { MatSnackBar } from '@angular/material/snack-bar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { normalizeShortcut, shortcutFromEvent } from '@cf/ui/actions';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatIcon } from '@angular/material/icon';
import { MatMenuModule, MatMenuTrigger } from '@angular/material/menu';
import { MatPaginatorIntl, MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { CfPaginatorIntl } from './cf-paginator-intl';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatTableModule } from '@angular/material/table';
import {
  cellKey, CF_KEYMAP, CfGridApi, FieldDef, formatNumber, GridDef, GridQuery, InputSource,
  Mode, resolveGridCellState, RowKey,
} from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { FilterChange, GridFilter } from './grid-filter';
import { EditSession, GridEditing, ServerErrors } from './grid-editing';
import { filterRows, GridRow, gridTotals, GridTotals, gridValue, pageRows, resolveColumns, sortRows } from './grid-query';

type Column = ReturnType<typeof resolveColumns>[number];
interface Position { row: number; col: number }
function sameShallow(a: object, b: object) {
  const keys = Object.keys(a);
  return keys.length === Object.keys(b).length &&
    keys.every(k => Object.is((a as Record<string, unknown>)[k], (b as Record<string, unknown>)[k]));
}
interface CellView {
  editable?: boolean;
  dirty?: boolean;
  marked: boolean;
  error?: string;
  session: EditSession | null;
  /** Kept to tell whether the cell changed; the template doesn't read it. */
  source?: InputSource;
}
/** One body row as the template sees it. The row's position comes from MatTable (`let i = index`), not from here. */
interface RowView<T> {
  row: T;
  key: RowKey;
  selected: boolean;
  draft?: boolean;
  cells: Record<string, string>;
  /** Empty for a read-only grid with no errors. */
  state: Record<string, CellView>;
}

@Component({
  selector: 'cf-grid',
  imports: [NgComponentOutlet, MatTooltipModule, MatTableModule, MatCheckboxModule, MatIcon, MatMenuModule, MatPaginatorModule,
    MatProgressBarModule, GridFilter, CfTextPipe, CdkTrapFocus],
  templateUrl: './cf-grid.html',
  styleUrl: './cf-grid.scss',
  // The paginator's captions come from the texts (see CfPaginatorIntl).
  providers: [{ provide: MatPaginatorIntl, useClass: CfPaginatorIntl }],
})
export class CfGrid<T extends GridRow = GridRow> implements CfGridApi<T> {
  readonly def = input.required<GridDef>();
  /** Text key of the grid's name for screen readers (the table's aria-label); without it the entity's name. */
  readonly label = input<string>();
  readonly mode = input<Mode>('Detail');
  // [rows] is the parent's snapshot. CfGridApi.rows() must stay a separate signal of current edits.
  // eslint-disable-next-line @angular-eslint/no-input-rename
  readonly inputRows = input.required<readonly T[]>({ alias: 'rows' });
  readonly context = input<Readonly<GridRow>>({});
  readonly serverErrors = input<ServerErrors>(new Map());
  readonly loading = input(false);
  readonly total = input(0);
  readonly totals = input<GridTotals>();
  readonly query = model<GridQuery>({ sort: [], filters: {}, match: 'all', page: null });
  readonly selected = model<readonly RowKey[]>([]);
  readonly rowActivated = output<T>();
  readonly rowAction = output<{ action: string; row: T }>();
  readonly exitStart = output<void>();
  readonly exitEnd = output<void>();
  protected readonly editing = new GridEditing<T>({
    def: this.def, mode: this.mode, inputRows: this.inputRows, context: this.context, serverErrors: this.serverErrors,
    move: direction => this.commit(direction), cancel: () => this.cancel(),
  });
  readonly rows = this.editing.rows;
  readonly saveObj = this.editing.saveObj;
  readonly cellErrors = this.editing.cellErrors;
  readonly valid = this.editing.valid;
  readonly dirty = this.editing.dirty;
  readonly errors = this.editing.errors;
  private readonly registry = this.editing.registry;
  private readonly injector = inject(Injector);
  private readonly pending = inject(PendingTasks);
  private readonly keymap = inject(CF_KEYMAP);
  // The template reference defaults to MatTable. Focus uses the native table's rows and cells.
  private readonly table = viewChild.required<unknown, ElementRef<HTMLTableElement>>('table', { read: ElementRef });
  protected readonly server = computed(() => this.def().data === 'server');
  protected readonly sizes = computed(() => {
    const paging = this.def().paging;
    return paging === false ? [] : paging?.sizes ?? [25, 50, 100];
  });
  protected readonly page = computed(() => this.def().paging === false ? null :
    this.query().page ?? { index: 0, size: this.sizes()[0] ?? 25 });
  protected readonly selection = computed(() => (this.def().selection ?? 'none') !== 'none');
  protected readonly actions = computed(() => this.def().rowActions ?? []);
  private readonly filterState = computed(() => ({ filters: this.query().filters, match: this.query().match }),
    { equal: (a, b) => a.filters === b.filters && a.match === b.match });
  private readonly filtered = computed(() => this.server() ? this.rows() :
    filterRows(this.rows(), this.def(), this.filterState()));
  private readonly sortKeys = computed(() => this.query().sort);
  private readonly sorted = computed(() => this.server() ? this.rows() :
    sortRows(this.filtered(), this.def(), this.sortKeys()));
  private readonly visible = computed(() => this.editing.project(
    this.server() ? this.rows() : pageRows(this.sorted(), this.page())));
  protected readonly rowCount = computed(() => this.length() + 1 + (this.summaries() ? 1 : 0) +
    (this.editing.trailing() !== null ? 1 : 0) + (this.editing.inserted() ? 1 : 0));
  protected readonly length = computed(() => this.server() ? this.total() : this.filtered().length);
  protected readonly offset = computed(() => {
    const page = this.page();
    return page ? page.index * page.size : 0;
  });
  protected readonly summaries = computed(() => {
    if (this.server()) return this.def().totals === false ? undefined : this.totals();
    return this.def().totals ? gridTotals(this.filtered(), this.def(), this.mode()) : undefined;
  });

  // Re-evaluated on every write (a rule may show a column), but `equal` keeps the same array while the
  // shown columns are the same, so formatters, the view cache and the column list stay put.
  private readonly fields = computed(() => resolveColumns(this.def()).filter(c =>
    resolveGridCellState(c.fieldDef, c, this.def(), this.mode(), false, {}).visible ||
    this.visible().some(row => this.editing.tracker()?.stateOf(this.keyOf(row), c.field)?.visible ??
      resolveGridCellState(c.fieldDef, c, this.def(), this.mode(), false, row).visible)),
  { equal: (a, b) => a.length === b.length && a.every((c, i) => sameShallow(c, b[i])) });
  protected readonly names = computed(() => [
    ...(this.def().showRowNumbers ? ['__number'] : []),
    ...(this.selection() ? ['__select'] : []),
    ...this.fields().map(c => c.field),
    ...(this.actions().length ? ['__actions'] : []),
  ]);
  protected readonly columns = computed(() => this.fields().map(c => {
    const priority = this.sortKeys().findIndex(s => s.field === c.field);
    const dir = this.sortKeys()[priority]?.dir;
    const value = this.summaries()?.[c.field];
    return {
      ...c, index: this.names().indexOf(c.field),
      sort: dir === 'asc' ? 'ascending' : dir === 'desc' ? 'descending' : 'none',
      sortIcon: dir === 'asc' ? 'arrow_upward' : dir === 'desc' ? 'arrow_downward' : null,
      // With several sort keys, a small number says which one applies first.
      sortRank: priority >= 0 && this.sortKeys().length > 1 ? priority + 1 : null,
      filtered: Object.hasOwn(this.query().filters, c.field),
      summaryText: value == null ? '' : formatNumber(value, c.summary === 'count' ? 0 : c.fieldDef.scale ?? 2),
    };
  }));

  // A definition or mode change invalidates all text. Paging and selection retain the cache.
  private readonly format = computed(() => {
    const def = this.def();
    const mode = this.mode();
    const columns = this.fields().map(c => ({ ...c, formatter: this.registry.formatterFor(c.fieldDef) }));
    const cache = new WeakMap<T, Record<string, string>>();
    return (row: T) => {
      let cells = cache.get(row);
      if (!cells) {
        cells = Object.fromEntries(columns.map(c => {
          const f = c.fieldDef;
          const visible = this.editing.tracker()?.stateOf(this.keyOf(row), f.name)?.visible ??
            resolveGridCellState(f, c, def, mode, false, row).visible;
          const text = !visible || f.secret ? '' : c.formatter?.(row[f.name], f, row) ?? String(gridValue(row, f) ?? '');
          return [f.name, text];
        }));
        cache.set(row, cells);
      }
      return cells;
    };
  });
  /** Row view models built so far. Specs read it to prove one write rebuilds one row. */
  private viewBuilds = 0;
  /**
   * Per-row view-model cache keyed by row key. A row is rebuilt only when one of ITS inputs changed: the row
   * object (the tracker replaces only the written row), selection, draft flag, or a cell's source, error or
   * editor. Editability and dirtiness follow from the row object, so they need no separate check.
   * Anything that affects every row (tracker, columns, formatters) starts a new cache.
   */
  private viewCache: { tracker: unknown; fields: unknown; format: unknown; rows: Map<RowKey, RowView<T>> } =
    { tracker: null, fields: null, format: null, rows: new Map() };
  protected readonly view = computed<readonly RowView<T>[]>(() => {
    const selected = new Set(this.selected());
    const tracker = this.editing.tracker();
    const editing = this.editing.session();
    const errors = this.cellErrors();
    const fields = this.fields();
    const format = this.format();
    let cache = this.viewCache;
    if (cache.tracker !== tracker || cache.fields !== fields || cache.format !== format) {
      cache = this.viewCache = { tracker, fields, format, rows: new Map() };
    }
    const stateful = !!tracker || errors.size > 0;
    const next = new Map<RowKey, RowView<T>>();
    const result = this.visible().map(row => {
      const key = this.keyOf(row);
      const isSelected = selected.has(key);
      const draft = tracker?.isDraft(key);
      const session = editing?.key === key ? editing : null;
      const error = (field: string) => errors.size ? errors.get(cellKey(key, field)) : undefined;
      const previous = cache.rows.get(key);
      const reusable = previous && previous.row === row && previous.selected === isSelected && previous.draft === draft &&
        (stateful ? fields.every(({ field }) => {
          const cell = previous.state[field];
          return cell && cell.source === tracker?.sourceOf(key, field) && cell.error === error(field) &&
            cell.session === (session?.field === field ? session : null);
        }) : !Object.keys(previous.state).length);
      if (reusable) {
        next.set(key, previous);
        return previous;
      }
      this.viewBuilds++;
      const state: Record<string, CellView> = stateful ? Object.fromEntries(fields.map(({ field }) => {
        const source = tracker?.sourceOf(key, field);
        return [field, {
          editable: tracker?.stateOf(key, field)?.editable,
          dirty: tracker?.isCellDirty(key, field) || (tracker?.isNew(key) && !!source),
          marked: source === 'ai' || source === 'scale' || source === 'barcode',
          error: error(field), source,
          session: session?.field === field ? session : null,
        }];
      })) : {};
      const view: RowView<T> = { row, key, selected: isSelected, cells: format(row), state, draft };
      next.set(key, view);
      return view;
    });
    // Rows that left the visible set are dropped, so the cache never outgrows one page.
    cache.rows = next;
    return result;
  });
  protected readonly trackRow = (_: number, item: { key: RowKey }) => item.key;

  constructor() {
    // Capture Enter before a closed Material select opens. An open list owns its selection keys.
    const host = inject(ElementRef<HTMLElement>).nativeElement;
    const capture = (event: KeyboardEvent) => {
      const target = event.target as HTMLElement;
      if (event.key === 'Enter' && target.matches('.cell-editor mat-select[aria-expanded="false"]')) {
        this.keydown(event);
      }
    };
    host.addEventListener('keydown', capture, true);
    inject(DestroyRef).onDestroy(() => host.removeEventListener('keydown', capture, true));
  }

  keyOf(row: T) { return this.editing.keyOf(row); }
  /** Material Symbols name for a row action; unknown actions get a neutral arrow. */
  protected actionIcon(action: string) {
    return ({ delete: 'delete', edit: 'edit', copy: 'content_copy', open: 'open_in_new' } as Record<string, string>)[action]
      ?? 'arrow_forward';
  }
  /**
   * Save / Search / F9: resolves the open cell's typed lookup text first (flush 'submit'). False: it could not be
   * resolved; the cell stays open with the typed text and its message, and gets the cursor.
   * F9 right after a digit can come before the cell's editor is drawn: it waits for the editor, or submit() would refuse in silence.
   */
  async flush(): Promise<boolean> {
    const session = this.editing.session();
    if (!session) return true;
    const release = this.pending.add();
    try {
      for (let n = 0; n < 200 && !session.ready && this.editing.session() === session; n++) await new Promise((next) => setTimeout(next, 10));
      if (!session.ready || this.editing.session() !== session || !session.inputs.ctx.pending()) return true;
      if (await session.inputs.ctx.flush('submit')) return true;
      if (this.editing.session() === session) {
        this.table().nativeElement.querySelector<HTMLElement>('.cell-editor [data-cf-input]')?.focus();
      }
      return false;
    } finally { release(); }
  }

  submit() {
    const session = this.editing.session();
    // A pending scan has no stored id yet. Keep the editor alive until the lookup resolves.
    if (session && (!session.ready || session.inputs.ctx.pending())) return false;
    this.editing.finish();
    return this.valid();
  }

  acceptSaved(rows: readonly T[]) { this.editing.load(rows); }
  /**
   * Screen-supplied rows (e.g. a batch lookup) enter through the same write path as an editor.
   * `allowAdd: false` stops the USER (no blank row, no Ctrl+Insert) and every other source; only the screen itself
   * ('system') may still add, e.g. a line for a scanned tag.
   */
  addRow(patch: Partial<T>, source: InputSource = 'user') {
    const tracker = this.editing.tracker();
    if (!tracker || (this.def().allowAdd === false && source !== 'system')) return undefined;
    const key = tracker.addRow({}, tracker.rows().length, true);
    tracker.updateRow(key, patch, source);
    if (tracker.commitDraft(key)) return key;
    tracker.deleteRows([key]);
    return undefined;
  }
  /** The screen removes a row, exactly as Ctrl+Delete does: Ctrl+Z in the grid brings it back. */
  deleteRow(key: RowKey): boolean {
    if (this.def().allowDelete === false) return false;
    this.editing.finish(); // an open editor freezes the row order, which would still name the removed row
    return this.editing.remove(key);
  }
  setCell(key: RowKey, field: string, value: unknown, source: InputSource = 'user') {
    return this.editing.setCell(key, field, value, source);
  }
  confirm(key: RowKey, field: string) { this.editing.tracker()?.confirm(key, field); }
  describe() {
    return { columns: this.fields().map(c => c.field), query: { ...this.query(), page: this.page() },
      visibleRowCount: this.view().filter(r => !r.draft).length, totals: this.summaries(),
      errors: this.errors(), dirty: this.dirty(), dirtyRows: Object.values(this.saveObj()).flat().map(row => this.keyOf(row)) };
  }

  private change(patch: Partial<GridQuery>) {
    this.editing.finish();
    const page = this.page();
    this.query.set({ ...this.query(), page: page && { ...page, index: 0 }, ...patch });
  }

  protected paginate(event: PageEvent) {
    this.change({ page: { index: event.pageIndex, size: event.pageSize } });
  }

  protected sort(column: Column, shift: boolean) {
    if (column.sortable === false) return;
    const field = column.field;
    const current = this.sortKeys().find(s => s.field === field);
    const sort = shift ? [...this.sortKeys()] : [];
    const index = current && shift ? sort.indexOf(current) : sort.length;
    if (current?.dir === 'desc') sort.splice(index, 1);
    else sort.splice(index, 1, { field, dir: current ? 'desc' : 'asc' });
    this.change({ sort });
  }

  protected filter(field: FieldDef, event: FilterChange, trigger: MatMenuTrigger) {
    const filters = { ...this.query().filters };
    if (event.filter) filters[field.name] = event.filter;
    else delete filters[field.name];
    if (event.match !== this.query().match ||
        JSON.stringify(event.filter) !== JSON.stringify(this.query().filters[field.name])) {
      this.change({ filters, match: event.match });
    }
    if (event.close) trigger.closeMenu();
  }

  protected toggle(key: RowKey) {
    if (!this.selection() || this.editing.tracker()?.isDraft(key)) return;
    this.selected.update(keys => keys.includes(key) ? keys.filter(k => k !== key)
      : this.def().selection === 'single' ? [key] : [...keys, key]);
  }

  private readonly position = signal<Position>({ row: 1, col: 0 });
  /** The active-cell ring only shows while focus is inside the grid (another part may hold it). */
  protected readonly hasFocus = signal(false);
  protected readonly active = computed(() => this.clamp(this.position()));
  private clamp({ row, col }: Position) {
    return { row: Math.max(0, Math.min(row, this.visible().length)),
      col: Math.max(0, Math.min(col, this.names().length - 1)) };
  }
  protected activate(event: Event) {
    if (event.type === 'focusin') this.hasFocus.set(true);
    if ((event.target as Element).closest('.cell-editor')) return;
    const cell = (event.target as Element).closest<HTMLTableCellElement>('th,td');
    if (!cell || cell.parentElement?.closest('tfoot')) return;
    const row = (cell.parentElement as HTMLTableRowElement).rowIndex;
    const session = this.editing.session();
    if (session && (this.view()[row - 1]?.key !== session.key || cell.dataset['cfField'] !== session.field)) {
      this.editing.finish();
    }
    this.position.set({ row, col: cell.cellIndex });
    if (event.type === 'click' && !(event.target as Element).closest('button,mat-checkbox')) cell.focus();
  }
  private focus(position: Position) {
    const p = this.clamp(position);
    const cell = this.table().nativeElement.rows[p.row]?.cells[p.col];
    if (!cell) return false;
    this.position.set(p);
    cell.focus();
    return true;
  }
  protected restoreHeader(col: number) { this.focus({ row: 0, col }); }
  focusFirst() { return this.focus(this.nextEditable(0, 0, 1) ?? { row: 1, col: 0 }); }
  focusLast() {
    const row = this.visible().length;
    return this.focus(this.nextEditable(row + 1, 0, -1) ?? { row, col: this.names().length - 1 });
  }

  /**
   * After a failed submit: the cursor goes to the first cell that SHOWS an error, in Enter order (rows, then columns),
   * not to the first editable cell, which may be fine. False when no error cell can take it (none, or filtered away).
   */
  focusFirstError() {
    return this.errors().some(e => e.rowKey !== undefined && this.focusCell(e.rowKey, e.field));
  }

  focusCell(key: RowKey, field: string) {
    const index = this.view().findIndex(r => r.key === key);
    const col = this.names().indexOf(field);
    return index >= 0 && col >= 0 && this.focus({ row: index + 1, col });
  }

  private nextEditable(row: number, col: number, direction: 1 | -1): Position | null {
    const tracker = this.editing.tracker();
    if (!tracker) return null;
    const columns = direction === 1 ? this.columns() : [...this.columns()].reverse();
    for (let i = row; i >= 0 && i <= this.view().length + 1; i += direction) {
      const item = this.view()[i - 1];
      if (!item) continue;
      for (const c of columns) {
        if (i === row && (c.index - col) * direction <= 0) continue;
        if (tracker.stateOf(item.key, c.field)?.editable) return { row: i, col: c.index };
      }
    }
    return null;
  }

  private refocus(position: Position) {
    this.position.set(position);
    // A commit may insert, remove or reorder DOM rows. Resolve the cell after MatTable renders.
    afterNextRender(() => {
      if (this.position() !== position || this.editing.session()) return;
      if (!this.elsewhere()) this.focus(position);
    }, { injector: this.injector });
  }

  /** The cursor is on another control of the screen: a shortcut right after Enter (F8, F6) put it there, and it stays there. */
  private elsewhere(): Element | null {
    const table = this.table().nativeElement;
    const active = table.ownerDocument.activeElement;
    return active && active !== table.ownerDocument.body && !table.contains(active) && !active.closest('.cdk-overlay-container') ? active : null;
  }

  private cancel() {
    const position = this.active();
    this.editing.finish(true);
    this.refocus(position);
  }

  private commit(direction: 1 | -1) {
    const session = this.editing.session();
    if (!session) return;
    const { row, col } = this.active();
    this.editing.finish();
    const index = this.view().findIndex(r => r.key === session.key);
    const next = index < 0 ? this.nextEditable(row, direction === 1 ? -1 : this.names().length, direction)
      : this.nextEditable(index + 1, col, direction);
    if (next) this.refocus(next);
    else {
      this.focus({ row, col });
      (direction === 1 ? this.exitEnd : this.exitStart).emit();
    }
  }

  /** Editable grid: edit the cell. Read-only grid (no tracker): activate the row, like Enter (a master list opens it). */
  protected cellDblclick(key: RowKey, row: T, def: FieldDef) {
    if (this.editing.tracker()) this.edit(key, def);
    else this.rowActivated.emit(row);
  }

  /** `opener` = the key that started the edit ('5', 'F2'); a printable opener is also the first typed text. */
  protected edit(key: RowKey, def: FieldDef, opener: string | null = null, typed = '') {
    if (this.editing.session() || !this.editing.tracker()?.stateOf(key, def.name)?.editable) return;
    const loader = this.registry.editorFor(def);
    if (!loader) return;
    const order = this.view().map(r => r.key);
    this.position.set({ row: order.indexOf(key) + 1, col: this.names().indexOf(def.name) });
    const session = this.editing.begin(key, def, order, opener, typed);
    const from = this.elsewhere();
    const display = (type: Type<unknown>) => {
      if (this.editing.session() !== session) return;
      this.editing.editor.set(type);
      afterNextRender(() => this.focusEditor(session, from), { injector: this.injector });
    };
    const fail = (error: unknown) => {
      if (this.editing.session() === session) this.cancel();
      this.editing.log(error, 'cf-grid editor ' + def.type);
    };
    try {
      const editor = loader();
      if (editor instanceof Promise) void this.pending.run(() => editor.then(display, fail));
      else display(editor);
    } catch (error) { fail(error); }
  }

  /**
   * Focus the editor's control. The editor already started with the buffered keys (ctx.start), so no key is
   * replayed: only the caret goes after the started text, so the rest of a scan appends instead of replacing.
   */
  private focusEditor(session: EditSession, from: Element | null) {
    if (session !== this.editing.session()) return;
    const now = this.elsewhere();
    if (now && now !== from) { // a shortcut was faster than the editor: what was typed counts, the cursor stays where it is
      session.ready = true;
      void (session.enter ? this.flushThenMove(session, 1, 'enter') : this.leftToNowhere(session));
      return;
    }
    const host = this.table().nativeElement.querySelector('.cell-editor');
    const control = host?.querySelector<HTMLElement>('[data-cf-input]:checked,[data-cf-input]:not([type=radio])') ??
      host?.querySelector<HTMLElement>('[data-cf-input]');
    if (!control) return;
    control.focus();
    if (session.typed && (control instanceof HTMLInputElement || control instanceof HTMLTextAreaElement)) {
      const end = control.value.length;
      control.setSelectionRange(end, end);
    }
    session.ready = true;
    if (session.enter) void this.flushThenMove(session, 1, 'enter');
  }

  /**
   * Commit the editor's pending text, then move like Enter / Tab. 'enter': an Enter that ended a scan burst (a lookup
   * resolving a scanned code, by Enter's rule). 'tab': Tab / Shift+Tab, by the stricter Tab rule (docs §6b).
   */
  private async flushThenMove(session: EditSession, direction: 1 | -1, reason: 'enter' | 'tab') {
    if (!session.inputs.ctx.pending()) {
      this.commit(direction); // nothing to resolve: move now, like a real Enter
      return;
    }
    // PendingTasks: the app (and whenStable in specs) counts the lookup round-trip as work in flight.
    const release = this.pending.add();
    try {
      const done = await session.inputs.ctx.flush(reason);
      if (done && this.editing.session() === session) this.commit(direction);
    } finally { release(); }
  }

  protected leave(event: FocusEvent) {
    const target = event.relatedTarget;
    // Focus into an overlay (filter menu, lookup list, datepicker) still belongs to the grid.
    if (!(target instanceof Element) || (!this.table().nativeElement.contains(target) &&
        !target.closest('.cdk-overlay-container'))) this.hasFocus.set(false);
    const session = this.editing.session();
    if (!session?.ready) return;
    if (target instanceof Element) {
      if (!target.closest('.cdk-overlay-container') && !this.table().nativeElement.contains(target)) this.editing.finish();
      return;
    }
    // relatedTarget null: a click on something that takes no focus (empty space), or the window / tab lost the focus.
    // Decide once the browser has moved the focus: a value typed and left this way must still count (C11).
    const release = this.pending.add();
    setTimeout(() => void this.leftToNowhere(session).finally(release));
  }

  /** Ends the edit, unless the window lost the focus or the focus came back. A lookup's typed text is settled first. */
  private async leftToNowhere(session: EditSession) {
    const doc = this.table().nativeElement.ownerDocument;
    const stays = () => {
      // Another edit already, or the window lost the focus (the user comes back to this cell).
      if (this.editing.session() !== session || !doc.hasFocus()) return true;
      const active = doc.activeElement;
      return !!active && active !== doc.body &&
        (this.table().nativeElement.contains(active) || !!active.closest('.cdk-overlay-container'));
    };
    if (stays()) return;
    // Unresolved lookup text: the strict background resolve. Not resolved → the editor stays open with the typed text
    // and its message, instead of closing on an empty cell.
    if (session.inputs.ctx.pending() && !(await session.inputs.ctx.settle())) return;
    if (!stays()) this.editing.finish();
  }

  private command(event: KeyboardEvent, key: RowKey | undefined) {
    const combo = shortcutFromEvent(event);
    const matches = (keys: readonly string[]) => keys.some(k => normalizeShortcut(k) === combo);
    const { row, col } = this.active();
    if (matches(this.keymap.undoDelete)) {
      const restored = this.editing.undo();
      if (restored !== undefined) {
        this.injector.get(MatSnackBar).dismiss();
        this.refocus({ row: this.view().findIndex(r => r.key === restored) + 1, col });
      }
    } else if (key !== undefined && matches(this.keymap.deleteRow) && this.def().allowDelete !== false) {
      if (this.editing.remove(key)) {
        this.injector.get(MatSnackBar).open(this.editing.text('CF_GRID_DELETED'), undefined, { duration: 3500 });
        this.refocus(this.clamp({ row, col }));
      }
    } else if (key !== undefined && matches(this.keymap.addRow) && this.def().allowAdd !== false) {
      const newKey = this.editing.insert(key, row);
      const first = this.columns().find(c => this.editing.tracker()?.stateOf(newKey, c.field)?.editable);
      if (first) this.edit(newKey, first.fieldDef);
    } else return false;
    return true;
  }

  protected keydown(event: KeyboardEvent) {
    if (event.defaultPrevented || event.isComposing) return;
    // Ctrl/Alt/Meta+Enter is a screen shortcut (e.g. Run a report), never grid navigation: let it bubble.
    if (event.key === 'Enter' && (event.ctrlKey || event.altKey || event.metaKey)) return;
    const session = this.editing.session();
    const printable = event.key.length === 1 && !event.ctrlKey && !event.altKey && !event.metaKey;
    if (session) {
      if (event.key === 'Escape') session.inputs.ctx.cancel();
      else if (!session.ready && printable) session.typed += event.key;
      else if (!session.ready && event.key === 'Enter') session.enter = true;
      else if (event.key === 'Tab' && session.inputs.ctx.pending()) void this.flushThenMove(session, event.shiftKey ? -1 : 1, 'tab');
      else if (event.key === 'Enter' || event.key === 'Tab') session.inputs.ctx.next(event.shiftKey ? -1 : 1);
      else return; // Native caret movement and undo belong to the editor.
      event.preventDefault();
      event.stopPropagation();
      return;
    }
    if (event.key === 'Tab') {
      const focused = this.table().nativeElement.ownerDocument.activeElement;
      (event.shiftKey ? this.exitStart : this.exitEnd).emit();
      if (this.table().nativeElement.ownerDocument.activeElement !== focused) event.preventDefault();
      return;
    }
    const { row, col } = this.active();
    const item = this.view()[row - 1];
    const column = this.columns().find(c => c.index === col);
    if (this.editing.tracker() && this.command(event, item?.key)) {
      event.preventDefault();
      event.stopPropagation();
      return;
    }
    if (item && column && this.editing.tracker()?.stateOf(item.key, column.field)?.editable) {
      const lookup = this.keymap.lookup.some(k => normalizeShortcut(k) === shortcutFromEvent(event));
      if (lookup || event.key === 'Enter' || (printable && event.key !== ' ')) {
        event.preventDefault();
        if (event.key === 'Enter' && item.key === this.editing.trailing() &&
            this.nextEditable(row, -1, 1)?.col === col) this.exitEnd.emit();
        else if (lookup || printable) this.edit(item.key, column.fieldDef, event.key, printable ? event.key : '');
        else this.edit(item.key, column.fieldDef);
        return;
      }
    }
    const cell = this.table().nativeElement.rows[row]?.cells[col];
    switch (event.key) {
      case 'ArrowLeft':
      case 'ArrowRight': {
        const direction = event.key === 'ArrowLeft' ? -1 : 1;
        // Row actions are reachable from the last cell without adding extra Tab stops.
        const buttons = Array.from(cell?.querySelectorAll('button') ?? []);
        const index = buttons.indexOf(event.target as HTMLButtonElement);
        if (item && buttons[index + direction]) buttons[index + direction].focus();
        else if (item && index === 0 && direction < 0) cell?.focus();
        else this.focus({ row, col: col + direction });
        break;
      }
      case 'ArrowUp': this.focus({ row: row - 1, col }); break;
      case 'ArrowDown':
        if (!row && event.altKey) cell?.querySelector<HTMLButtonElement>('[data-cf-action="filter"]')?.click();
        else this.focus({ row: row + 1, col });
        break;
      case 'Home': this.focus({ row: event.ctrlKey ? 0 : row, col: 0 }); break;
      case 'End': this.focus({ row: event.ctrlKey ? this.view().length : row, col: this.names().length - 1 }); break;
      case 'PageUp':
      case 'PageDown': {
        const step = Math.max(1, Math.floor(this.table().nativeElement.parentElement!.clientHeight /
          (cell?.offsetHeight || 32)) - 1);
        this.focus({ row: row + (event.key === 'PageUp' ? -step : step), col });
        break;
      }
      case 'Enter':
        if ((event.target as Element).closest('button')) return;
        if (item) this.rowActivated.emit(item.row);
        else if (column) this.sort(column, event.shiftKey);
        break;
      case ' ':
        if ((event.target as Element).closest('button,input')) return;
        if (item) this.toggle(item.key);
        break;
      default: return;
    }
    event.preventDefault();
  }
}
