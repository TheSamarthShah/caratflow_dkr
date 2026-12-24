import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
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
  ADD_ONLY_ACTION_IDS,
  CF_ERROR_LOGGER,
  CF_KEYMAP,
  CF_TEXT_RESOLVER,
  CfDataSource,
  CfScreenError,
  CfScreenParts,
  CfScreenTemplate,
  EntityDef,
  FieldMessage,
  GridDef,
  GridQuery,
  MASTER_ACTION_IDS,
  MasterActionId,
  MasterCommandConfig,
  MasterScreenConfig,
  Mode,
  SaveObj,
} from '@cf/ui/core';
import { CfBanner, CfErrorSummary } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfTextPipe } from '@cf/ui/text';
import { CfDraft, draftKey, DraftStore, withoutSecrets } from '../draft-store';
import { CF_DRAFT_SCOPE, CfTemplateRegistry } from '../registry';
import { CF_SCREEN_ACCESS, capEntityAccess } from '../screen-access';
import { CfConfirm, CfDirtyAware } from '../unsaved-changes';

type Row = Record<string, unknown>;
type PartName = 'list' | 'form';

const DRAFT_DEBOUNCE_MS = 1000;
const DEFAULT_PAGE_SIZES = [25, 50, 100];

const BADGE: Record<Mode, string> = { Add: 'cf-badge--add', Copy: 'cf-badge--add', Edit: 'cf-badge--edit', Detail: 'cf-badge--detail' };

/**
 * JSON-configured MASTER template (docs/cf-ui-design.md §6 Templates, D12): list grid + form.
 *
 * The container: it owns mode + initial (always changed together), list loading, saving through the
 * named CfDataSource, routing server messages to the form, the browser draft and the screen actions.
 * cf-grid and cf-form stay presenters. The host (cf-screen-host) resolves and validates the config
 * and the entity first, so both inputs are known-good here.
 */
@Component({
  selector: 'cf-master-screen',
  imports: [CfGrid, CfForm, CfBanner, CfErrorSummary, CfStatusBar, CfTextPipe, MatIcon],
  templateUrl: './cf-master-screen.html',
  styleUrl: './cf-master-screen.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'cf-master',
    '[attr.data-cf-screen]': 'config().id',
    // Leaving the page (reload, close tab) with unsaved work: the browser asks. Its text can't be customised.
    '(window:beforeunload)': 'onBeforeUnload($event)',
  },
})
export class CfMasterScreen implements CfScreenTemplate, CfDirtyAware {
  readonly config = input.required<MasterScreenConfig>();
  readonly entity = input.required<EntityDef>();

  private readonly templates = inject(CfTemplateRegistry);
  private readonly confirm = inject(CfConfirm);
  protected readonly registry = inject(ScreenActionRegistry);
  protected readonly keymap = inject(CF_KEYMAP);
  private readonly text = inject(CF_TEXT_RESOLVER);
  private readonly logError = inject(CF_ERROR_LOGGER);
  private readonly draftScope = inject(CF_DRAFT_SCOPE);
  private readonly screenAccess = inject(CF_SCREEN_ACCESS);
  private readonly injector = inject(Injector);

  /** The app's access policy for this screen (re-evaluated when the user's permissions change). */
  private readonly access = computed(() => this.screenAccess(this.config().id));
  /** No save action → nothing the user types could be kept, so every field is read-only. */
  private readonly readOnly = computed(() => !this.allowedActions().has('save') && !this.allowedActions().has('saveNew'));
  /** The entity cf-form gets: permission caps folded into each field's mode caps (see capEntityAccess). */
  protected readonly formEntity = computed<EntityDef>(() =>
    capEntityAccess(this.entity(), this.access().fields, this.readOnly()));

  // ---------------------------------------------------------------- list
  private readonly dataSource = computed<CfDataSource<Row>>(() => this.templates.dataSource(this.config().dataSource));
  protected readonly gridDef = computed<GridDef>(() => ({
    entity: this.entity(),
    columns: this.config().list.columns,
    data: 'server',
    paging: { sizes: this.pageSizes() },
    selection: 'none',
  }));
  private readonly pageSizes = computed(() => this.config().list.pageSizes ?? DEFAULT_PAGE_SIZES);
  /**
   * linkedSignal: a writable signal that RESETS whenever its source changes. The grid writes it (sort,
   * filter, page); opening another screen (a new config) starts again from that config's defaults.
   */
  protected readonly query = linkedSignal<GridQuery>(() => ({
    sort: this.config().list.defaultSort ?? [],
    filters: this.config().list.defaultFilters ?? {},
    match: 'all',
    page: { index: 0, size: this.pageSizes()[0] },
  }));
  protected readonly rows = signal<Row[]>([]);
  protected readonly total = signal(0);
  protected readonly listLoading = signal(false);
  /** Increments per list request: an older, slower answer never overwrites a newer one. */
  private listRequest = 0;
  /** Until the first list answer: a read-only user starts in the list, but only once it has rows (see loadList). */
  private firstListLoad = true;

  // ---------------------------------------------------------------- record (owned by THIS template)
  protected readonly mode = signal<Mode>('Add');
  protected readonly initial = signal<Row>({});
  protected readonly value = signal<Row>({});
  protected readonly formMessages = signal<readonly FieldMessage[]>([]);
  /** Server messages without a field (conflict, not found…), resolved text. */
  protected readonly screenMessages = signal<readonly string[]>([]);
  /** Why the list or the record could not be loaded: a banner of its own, never the save summary ("fix these"). */
  protected readonly loadError = signal<string | null>(null);
  /** The error summary shows only after a save attempt, never while the user is still typing. */
  protected readonly showSummary = signal(false);
  protected readonly saving = signal(false);
  protected readonly loadingRecord = signal(false);

  private readonly list = viewChild.required<CfGrid>('list');
  private readonly form = viewChild.required<CfForm>('form');
  private readonly saveButton = viewChild<ElementRef<HTMLButtonElement>>('saveButton');
  protected readonly parts = new CfScreenParts<PartName>({ list: this.list, form: this.form });
  protected readonly current = signal<PartName | null>(null);
  /** Parts may be read only after the first render (their required inputs are bound then). */
  protected readonly viewReady = signal(false);

  /** Key of the record being edited/shown; null while adding. */
  protected readonly recordKey = computed(() => {
    const mode = this.mode();
    return mode === 'Edit' || mode === 'Detail' ? (this.initial()[this.entity().rowKey] ?? null) : null;
  });
  protected readonly dirty = computed(() => this.viewReady() && this.mode() !== 'Detail' && this.form().dirty());
  protected readonly summaryErrors = computed<readonly CfScreenError[]>(() =>
    this.showSummary() && this.viewReady() ? this.parts.errors() : [],
  );

  // ---------------------------------------------------------------- draft
  protected readonly draftOffer = signal<CfDraft | null>(null);
  private draftTimer: ReturnType<typeof setTimeout> | undefined;
  private readonly draftsEnabled = computed(() => this.config().draft !== false);

  // ---------------------------------------------------------------- actions
  private readonly allowedActions = computed<ReadonlySet<MasterActionId>>(() => {
    const cfg = this.config();
    const configured = cfg.actions ?? (cfg.addOnly ? ADD_ONLY_ACTION_IDS : MASTER_ACTION_IDS);
    const permitted = this.access().actions;
    return new Set(permitted ? configured.filter((id) => permitted.includes(id)) : configured);
  });
  private readonly busy = computed(() => this.saving() || this.loadingRecord() || this.commandRunning());

  private readonly actionList: (ScreenAction & { id: MasterActionId | string })[] = [
    this.action('save', 'CF_ACTION_SAVE', this.keymap.save, () => this.mode() !== 'Detail', () => this.save(false)),
    this.action('saveNew', 'CF_ACTION_SAVE_NEW', this.keymap.saveAndNew, () => this.mode() !== 'Detail', () => this.save(true)),
    this.action('new', 'CF_ACTION_NEW', this.keymap.newRecord, () => true, () => this.newRecord()),
    this.action('edit', 'CF_ACTION_EDIT', this.keymap.editRecord, () => this.mode() === 'Detail' && this.recordKey() !== null,
      () => this.setMode('Edit')),
    this.action('copy', 'CF_ACTION_COPY', this.keymap.copyRecord, () => this.recordKey() !== null, () => this.copy()),
    this.action('cancel', 'CF_ACTION_CANCEL', this.keymap.cancel, () => this.mode() !== 'Detail', () => this.cancel()),
    this.partAction('nextPart', 'CF_ACTION_NEXT_PART', this.keymap.nextPart, () => this.parts.focusNext(this.current())),
    this.partAction('prevPart', 'CF_ACTION_PREV_PART', this.keymap.prevPart, () => this.parts.focusPrev(this.current())),
    this.partAction('part1', 'CF_ACTION_GO_TO_LIST', [this.keymap.parts[0]], () => this.parts.focusPart(0)),
    this.partAction('part2', 'CF_ACTION_GO_TO_FORM', [this.keymap.parts[1]], () => this.parts.focusPart(1)),
  ];
  /** CfScreenTemplate: action ids an AI agent may see (it runs them through ScreenActionRegistry). */
  readonly actions = this.actionList.map((a) => a.id);

  /** Toolbar buttons, in config order. */
  protected readonly toolbar = computed(() => {
    const allowed = this.allowedActions();
    return this.actionList.filter((a) => allowed.has(a.id as MasterActionId));
  });

  // ---------------------------------------------------------------- commands (config.commands)
  /** Configured commands the app's access policy allows (it narrows, never widens). */
  private readonly allowedCommands = computed<readonly MasterCommandConfig[]>(() => {
    const permitted = this.access().commands;
    const configured = this.config().commands ?? [];
    return permitted ? configured.filter((c) => permitted.includes(c.id)) : configured;
  });
  /** One ScreenAction per allowed command; rebuilt (and re-registered, see constructor) when that list changes. */
  protected readonly commandActions = computed<ScreenAction[]>(() => this.allowedCommands().map((c) => this.commandAction(c)));
  private readonly commandRunning = signal(false);
  protected readonly statusKeys = computed(() =>
    keyHints(this.registry.actions(), ['save', 'saveNew', 'new', 'edit', 'cancel', 'nextPart']),
  );
  protected readonly status = computed(() => [
    this.text('CF_RECORD_COUNT', { count: this.total() }),
    ...(this.dirty() ? [this.text('CF_UNSAVED')] : []),
  ]);
  protected readonly badgeClass = computed(() => BADGE[this.mode()]);
  /** When the draft was written, as the user reads times (dd/MM/yyyy, 24h). */
  protected readonly draftTime = (draft: CfDraft) =>
    new Date(draft.savedAt).toLocaleString('en-IN', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
  protected readonly shortcutOf = (a: ScreenAction) => (typeof a.shortcut === 'string' ? a.shortcut : a.shortcut?.[0]);

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register(this.actionList, { destroyRef });
    // Commands come from the config (an input), so they register in an effect: a new config or a change of
    // permissions unregisters the old set (onCleanup) and registers the new one.
    effect((onCleanup) => {
      const commands = this.commandActions();
      if (!commands.length) return;
      const unregister = untracked(() => this.registry.register(commands));
      onCleanup(unregister);
    });
    afterNextRender(() => {
      this.viewReady.set(true);
      this.offerDraft(null);
      // The cursor starts in the form: the screen opens on a new record. The form keeps this wish until its lazy
      // editors have loaded. A user who may not edit has nothing to type: they start in the list (loadList).
      if (!this.readOnly()) this.form().focusFirst();
    });

    // List: reload whenever the query or the data source changes.
    effect(() => {
      const query = this.query();
      const source = this.dataSource();
      untracked(() => void this.loadList(source, query));
    });

    // Draft autosave: debounced, only for real unsaved work, never in Detail.
    effect(() => {
      const mode = this.mode();
      const value = this.value();
      const dirty = this.dirty();
      untracked(() => this.scheduleDraft(mode, value, dirty));
    });
    destroyRef.onDestroy(() => clearTimeout(this.draftTimer));
  }

  // ---------------------------------------------------------------- CfDirtyAware / CfScreenTemplate

  hasUnsavedChanges(): boolean {
    return this.dirty();
  }

  describe(): unknown {
    return {
      screen: this.config().id,
      kind: 'master',
      mode: this.mode(),
      recordKey: this.recordKey(),
      valid: this.viewReady() ? this.parts.valid() : null,
      parts: this.viewReady() ? this.parts.describe() : null,
      actions: this.registry.list().filter((a) =>
        this.actions.includes(a.id) || this.commandActions().some((c) => c.id === a.id)),
    };
  }

  // ---------------------------------------------------------------- template events

  /** Enter / double-click on a list row. */
  protected async openRow(row: Row): Promise<void> {
    const key = row[this.entity().rowKey];
    if (key === undefined || key === null) return;
    if (key === this.recordKey() && !this.dirty()) {
      this.form().focusFirst();
      return;
    }
    if (!(await this.confirmDiscard())) return;
    await this.openRecord(key);
  }

  protected onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.dirty()) event.preventDefault(); // modern browsers then show their own "leave site?" prompt
  }

  protected goToError(error: CfScreenError): void {
    if (error.part === 'form') this.form().focusField(error.field);
  }

  /** Enter past the last form field → the Save button, so the next Enter saves. */
  protected formDone(): void {
    this.saveButton()?.nativeElement.focus();
  }

  protected restoreDraft(): void {
    const draft = this.draftOffer();
    this.draftOffer.set(null);
    if (!draft) return;
    this.load(draft.mode, draft.base);
    // The form resets in its own effect during the next render; apply the edits after that.
    // 'system': a restore writes back what this same screen held, read-only and lookup-filled fields included.
    afterNextRender(() => this.form().set(draft.values, 'system'), { injector: this.injector });
  }

  protected discardDraft(): void {
    this.draftOffer.set(null);
    this.currentDraftStore()?.clear();
  }

  // ---------------------------------------------------------------- actions

  private async newRecord(): Promise<void> {
    if (!(await this.confirmDiscard())) return;
    this.load('Add', {});
    this.offerDraft(null);
    this.focusFormSoon();
  }

  private async copy(): Promise<void> {
    if (!(await this.confirmDiscard())) return;
    this.load('Copy', this.initial()); // FormEngine clears keys and the row version for Copy
    this.focusFormSoon();
  }

  private setMode(mode: Mode): void {
    this.load(mode, this.initial());
    this.focusFormSoon();
  }

  private async cancel(): Promise<void> {
    if (!(await this.confirmDiscard())) return;
    clearTimeout(this.draftTimer);
    this.currentDraftStore()?.clear();
    this.clearMessages();
    this.load(this.mode(), this.initial());
  }

  private async save(andNew: boolean): Promise<void> {
    this.clearMessages();
    this.showSummary.set(true);
    // Typed lookup text is resolved first; what can't be resolved keeps the cursor there with its message.
    if (!(await this.form().flush())) return;
    if (!this.form().submit()) {
      this.parts.focusFirstInvalid();
      return;
    }
    const mode = this.mode();
    const record = this.value();
    const changes: SaveObj<Row> = { add: [], update: [], delete: [] };
    (mode === 'Edit' ? changes.update : changes.add).push({ ...record });
    const draftStore = this.currentDraftStore();

    this.saving.set(true);
    try {
      const outcome = await this.dataSource().save(changes);
      if (!outcome.ok) {
        this.applyMessages(outcome.messages);
        return;
      }
      clearTimeout(this.draftTimer);
      draftStore?.clear(); // saved: the draft is obsolete
      this.showSummary.set(false);
      const key = mode === 'Edit' ? this.recordKey() : outcome.insertedKeys?.[0];
      void this.loadList(this.dataSource(), this.query());

      // addOnly: a saved row can't be edited, so the next new one starts (22K, 18K, silver typed one after another).
      if (andNew || this.config().addOnly || key === undefined || key === null) {
        this.load('Add', {});
      } else {
        // Save & Stay: reload, so the form shows what the SERVER stored (normalised code, new rowVersion).
        await this.openRecord(key, false);
      }
      this.focusFormSoon();
    } catch (error) {
      this.logError(error, `cf-master-screen ${this.config().id}: save`);
      this.screenMessages.set([this.text('CF_SAVE_FAILED')]);
    } finally {
      this.saving.set(false);
    }
  }

  // ---------------------------------------------------------------- helpers

  /** mode + initial change TOGETHER, and a fresh object makes the form reset even for the same data. */
  private load(mode: Mode, record: Row): void {
    this.initial.set({ ...record });
    this.mode.set(mode);
  }

  private async openRecord(key: unknown, offerDraft = true): Promise<void> {
    this.loadingRecord.set(true);
    this.clearMessages();
    try {
      const record = await this.dataSource().get(key);
      this.load(this.config().addOnly ? 'Detail' : 'Edit', record);
      this.loadError.set(null);
      if (offerDraft) this.offerDraft(key);
    } catch (error) {
      this.logError(error, `cf-master-screen ${this.config().id}: get ${String(key)}`);
      this.loadError.set(this.loadFailure(error));
    } finally {
      this.loadingRecord.set(false);
    }
  }

  private async loadList(source: CfDataSource<Row>, query: GridQuery): Promise<void> {
    const request = ++this.listRequest;
    this.listLoading.set(true);
    try {
      const result = await source.list(query);
      if (request !== this.listRequest) return;
      this.rows.set(result.rows);
      this.total.set(result.total);
      this.loadError.set(null);
      if (this.firstListLoad && this.readOnly()) this.focusListOnce();
    } catch (error) {
      if (request !== this.listRequest) return;
      this.logError(error, `cf-master-screen ${this.config().id}: list`);
      this.loadError.set(this.loadFailure(error));
    } finally {
      if (request === this.listRequest) {
        this.listLoading.set(false);
        this.firstListLoad = false;
      }
    }
  }

  /** After the FIRST list answer only (never after a sort, filter or page), and only if nothing has the focus. */
  private focusListOnce(): void {
    afterNextRender(() => {
      const active = document.activeElement;
      if (!active || active === document.body) this.list().focusFirst();
    }, { injector: this.injector });
  }

  /** INLINE messages with a field go under that field; everything else to the summary. */
  private applyMessages(messages: readonly FieldMessage[]): void {
    const inline = messages.filter((m) => m.displayType === 'INLINE' && m.field);
    this.formMessages.set(inline.map((m) => ({ ...m, field: stripPart(m.field!) })));
    this.screenMessages.set(messages.filter((m) => !inline.includes(m)).map((m) => m.text));
    afterNextRender(() => this.parts.focusFirstInvalid(), { injector: this.injector });
  }

  /** The data source's words for a failed load (a refusal says so), else the general text. */
  private loadFailure(error: unknown): string {
    return this.dataSource().describeError?.(error) || this.text('CF_LOAD_FAILED');
  }

  private clearMessages(): void {
    this.formMessages.set([]);
    this.screenMessages.set([]);
    this.showSummary.set(false);
  }

  private async confirmDiscard(): Promise<boolean> {
    if (!this.dirty()) return true;
    const ok = await this.confirm.discardChanges();
    if (ok) {
      clearTimeout(this.draftTimer);
      this.currentDraftStore()?.clear();
    }
    return ok;
  }

  private focusFormSoon(): void {
    afterNextRender(() => this.form().focusFirst(), { injector: this.injector });
  }

  private storeFor(recordKey: unknown): DraftStore | null {
    if (!this.draftsEnabled()) return null;
    const key = draftKey(this.draftScope(), this.config().id, recordKey);
    return key ? new DraftStore(key) : null;
  }

  private currentDraftStore(): DraftStore | null {
    return this.storeFor(this.recordKey());
  }

  private offerDraft(recordKey: unknown): void {
    this.draftOffer.set(this.storeFor(recordKey)?.load() ?? null);
  }

  private scheduleDraft(mode: Mode, value: Row, dirty: boolean): void {
    clearTimeout(this.draftTimer);
    if (mode === 'Detail' || !dirty) return;
    const store = this.currentDraftStore();
    if (!store) return;
    const base = this.initial();
    this.draftTimer = setTimeout(() => {
      store.save({
        version: 1,
        savedAt: new Date().toISOString(),
        mode,
        base,
        values: withoutSecrets(this.entity(), value), // a PAN never goes to localStorage
      });
    }, DRAFT_DEBOUNCE_MS);
  }

  private action(id: MasterActionId, label: string, shortcut: readonly string[], when: () => boolean,
    run: () => unknown): ScreenAction {
    return {
      id,
      label,
      shortcut,
      enabled: computed(() => this.allowedActions().has(id) && !this.busy() && when()),
      run: () => run() as void,
    };
  }

  /**
   * A configured command acts on the STORED record: it needs one open (Edit/Detail) and no unsaved edits,
   * which the user would otherwise lose (or, worse, think the command used).
   */
  private commandAction(c: MasterCommandConfig): ScreenAction {
    return {
      id: c.id,
      label: c.label,
      shortcut: c.shortcut,
      enabled: computed(() => this.recordKey() !== null && !this.dirty() && !this.busy()),
      run: () => this.runCommand(c),
    };
  }

  private async runCommand(c: MasterCommandConfig): Promise<void> {
    const key = this.recordKey();
    if (key === null) return;
    this.clearMessages();
    this.commandRunning.set(true);
    try {
      const result = await this.templates.command(c.command).run({
        screenId: this.config().id,
        recordKey: key,
        record: { ...this.initial() },
      });
      if (result?.reload) {
        void this.loadList(this.dataSource(), this.query());
        await this.openRecord(key, false);
      }
    } catch (error) {
      this.logError(error, `cf-master-screen ${this.config().id}: command ${c.id}`);
      this.screenMessages.set([this.text('CF_COMMAND_FAILED')]);
    } finally {
      this.commandRunning.set(false);
    }
  }

  private partAction(id: string, label: string, shortcut: readonly (string | undefined)[], run: () => unknown): ScreenAction {
    return { id, label, shortcut: shortcut.filter((s): s is string => !!s), enabled: signal(true), run: () => void run() };
  }
}

/** `form.partyCode` → `partyCode`; a plain `party_code` stays (cf-form also matches serverName). */
function stripPart(field: string): string {
  return field.startsWith('form.') ? field.slice(5) : field;
}
