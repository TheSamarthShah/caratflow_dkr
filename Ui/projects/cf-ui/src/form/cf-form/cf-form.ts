import { NgComponentOutlet } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  input,
  isDevMode,
  model,
  output,
  PendingTasks,
  signal,
  Type,
  untracked,
} from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { normalizeShortcut, shortcutFromEvent } from '@cf/ui/actions';
import {
  CF_ERROR_LOGGER,
  CF_KEYMAP,
  CF_TEXT_RESOLVER,
  CfEditorLoader,
  CfFieldContext,
  CfFormApi,
  CfPartError,
  CfRegistry,
  createEditorHooks,
  EntityDef,
  FieldChange,
  FieldDef,
  FieldMessage,
  FormDescription,
  FormEngine,
  FormLayout,
  InputSource,
  layoutFieldNames,
  MachineSource,
  Mode,
  storageOf,
  WriteResult,
} from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';

interface FieldView {
  name: string;
  def: FieldDef;
  span: number;
  newRow: boolean;
  ctx: CfFieldContext;
  /** Stable object for ngComponentOutletInputs (a new literal per check would re-set inputs). */
  inputs: { ctx: CfFieldContext };
}

/** Sources that mark a value as "machine-filled, not yet confirmed by a person". */
const MACHINE_SOURCES: ReadonlySet<InputSource> = new Set<InputSource>(['ai', 'scale', 'barcode']);
const FOCUSABLE = 'input:not([type=hidden]):not([disabled]), textarea, select, [tabindex]:not([tabindex="-1"])';
const EMPTY: Record<string, unknown> = {};

/**
 * A focus request kept until the editors have loaded. Only the WISH is stored, not a field: mode, values and errors
 * may change before it is carried out, so the target is worked out then.
 */
type FocusWish = { kind: 'first' } | { kind: 'last' } | { kind: 'field'; name: string } | { kind: 'firstError' };

let nextId = 0;

/**
 * Metadata-driven form (docs/cf-ui-design.md §6): renders `layout` sections → fields through the
 * editor registry, wires every editor to ONE FormEngine, and owns the field-level keyboard flow.
 *
 * A PRESENTER: it never loads, saves or calls an API, and knows nothing about lookups ('lookup' is
 * just another registered editor). The screen TEMPLATE owns `mode` and `initial` (changed together;
 * the form resets when either changes), registers Save/Cancel as ScreenActions, and reads this form
 * through its public CfFormApi surface (`viewChild(CfForm)`).
 */
@Component({
  selector: 'cf-form',
  imports: [NgComponentOutlet, MatIcon, CfTextPipe],
  templateUrl: './cf-form.html',
  styleUrl: './cf-form.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[attr.data-cf-mode]': 'mode()', '[attr.aria-busy]': '!ready()' },
})
export class CfForm implements CfFormApi {
  readonly entity = input.required<EntityDef>();
  readonly layout = input<FormLayout | null>(null);
  readonly mode = input.required<Mode>();
  /** Two-way: `[(value)]="record"`. `model()` is an input + output pair the engine writes into. */
  readonly value = model<Record<string, unknown>>({});
  readonly initial = input<Record<string, unknown>>(EMPTY);
  readonly messages = input<readonly FieldMessage[]>([]);

  readonly changed = output<FieldChange>();
  /** Enter pressed past the last field: the template moves on to the next part. */
  readonly exitEnd = output<void>();
  /** Shift+Enter pressed before the first field. */
  readonly exitStart = output<void>();

  private readonly registry = inject(CfRegistry);
  private readonly resolveText = inject(CF_TEXT_RESOLVER);
  private readonly logError = inject(CF_ERROR_LOGGER);
  private readonly keymap = inject(CF_KEYMAP);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly uid = `cf-form-${nextId++}`;

  /** Without a layout: one section with every field in entity order. */
  protected readonly effectiveLayout = computed<FormLayout>(
    () => this.layout() ?? { sections: [{ fields: this.entity().fields.map((f) => f.name) }] },
  );

  /** The form brain. Templates normally use the CfFormApi members below; `engine.onChange()` is for screen hooks. */
  readonly engine = new FormEngine({
    entity: this.entity,
    layout: this.effectiveLayout,
    mode: this.mode,
    value: this.value,
    initial: this.initial,
    messages: this.messages,
    validators: this.registry.validators,
    logError: this.logError,
  });

  protected readonly detail = computed(() => this.mode() === 'Detail');

  // ---------------------------------------------------------------- CfFormApi: state
  readonly valid = this.engine.isValid;
  readonly dirty = this.engine.dirty;
  readonly modified = this.engine.modifiedFields;

  /** Errors as SHOWN to the user (after touch/submit; server errors always), in layout order. */
  readonly errors = computed<readonly CfPartError[]>(() => {
    const defs = new Map(this.entity().fields.map((f) => [f.name, f] as const));
    const result: CfPartError[] = [];
    for (const name of layoutFieldNames(this.effectiveLayout())) {
      const def = defs.get(name);
      const text = def && this.engine.stateOf(name)?.visible ? this.errorText(name) : null;
      if (def && text) result.push({ field: name, label: this.resolveText(def.label), text });
    }
    return result;
  });

  private readonly contexts = computed(
    () => new Map(this.entity().fields.map((def) => [def.name, this.createContext(def)] as const)),
  );

  protected readonly sections = computed(() => {
    const contexts = this.contexts();
    return this.effectiveLayout().sections.map((section) => ({
      title: section.title,
      span: section.span ?? 1,
      columns: section.columns ?? 3,
      fields: section.fields
        .map((f) => (typeof f === 'string' ? { name: f } : f))
        .filter((f) => contexts.has(f.name))
        .map<FieldView>((f) => {
          const ctx = contexts.get(f.name)!;
          return { name: f.name, def: ctx.def, span: f.span ?? 1, newRow: !!f.newRow, ctx, inputs: { ctx } };
        }),
    }));
  });

  /** Loaded editor component per field. Async (lazy) editors appear once their chunk has loaded. */
  private readonly editorTypes = signal<ReadonlyMap<string, Type<unknown>>>(new Map());
  /** Fields whose editor failed to load (logged): they render nothing instead of blocking the form. */
  private readonly failedEditors = signal<ReadonlySet<string>>(new Set());
  // PendingTasks: tells Angular "async work in flight", so whenStable() (tests, SSR) waits for editor chunks.
  private readonly pendingTasks = inject(PendingTasks);

  /**
   * Render only when EVERY editor is loaded: fields popping in one by one would shift the layout
   * and the Enter order under the user's fingers. Detail mode needs no editors.
   */
  protected readonly ready = computed(() => {
    if (this.detail()) return true;
    const types = this.editorTypes();
    const failed = this.failedEditors();
    return this.sections().every((s) => s.fields.every((f) => types.has(f.name) || failed.has(f.name)));
  });

  private readonly keys = computed(() => {
    const set = (list: readonly string[]) => new Set(list.map(normalizeShortcut));
    const k = this.keymap;
    return { next: set(k.next), prev: set(k.prev) };
  });

  /** A focus request made before the editors had loaded, with the element that had the focus at that moment. */
  private pendingFocus: { wish: FocusWish; from: Element | null } | null = null;
  /**
   * The field the FORM put the cursor in (not the user), as long as the user has not worked in it. Its blur is not a
   * "touch": leaving an untouched, auto-focused required field by mouse must not greet the user with a red error.
   */
  private quietField: string | null = null;

  constructor() {
    // The screen changes mode and initial together → rebuild the starting value once.
    effect(() => {
      this.mode();
      this.initial();
      untracked(() => this.engine.reset());
    });

    effect(() => {
      const error = this.engine.configError();
      if (error) this.logError(error, 'cf-form config');
      if (isDevMode()) for (const w of this.engine.configWarnings()) console.warn(`cf-form: ${w}`);
    });

    effect(() => this.loadEditors(this.entity().fields));

    const off = this.engine.onChange('*', (change) => {
      if (change.field === this.quietField) this.quietField = null; // a value arrived: no longer untouched
      this.changed.emit(change);
    });
    inject(DestroyRef).onDestroy(off);

    // Capture phase: runs BEFORE the focused control's own handler, so Enter on a closed mat-select
    // moves on instead of opening it. Keyboard flow is field-level, so it lives here, not in ScreenActions.
    const el = this.host.nativeElement;
    const onKeydown = (e: KeyboardEvent) => this.onKeydown(e);
    el.addEventListener('keydown', onKeydown, true);
    inject(DestroyRef).onDestroy(() => el.removeEventListener('keydown', onKeydown, true));

    // A click anywhere drops a kept focus request: never take the focus away from where the user put it.
    // Capture phase on the document, so a handler that stops the event further down cannot hide the click.
    const doc = el.ownerDocument;
    const onPointerdown = (e: Event) => {
      this.pendingFocus = null;
      this.claimQuietField(e.target);
    };
    doc.addEventListener('pointerdown', onPointerdown, true);
    inject(DestroyRef).onDestroy(() => {
      doc.removeEventListener('pointerdown', onPointerdown, true);
      this.pendingFocus = null;
    });

    // afterRenderEffect: an effect that runs AFTER Angular has updated the DOM. When ready() turns true the fields
    // have just been drawn, so a kept focus request can find its input now.
    afterRenderEffect(() => {
      if (this.ready()) untracked(() => this.carryOutPendingFocus());
    });
  }

  // ---------------------------------------------------------------- CfFormApi: methods

  /** Write through the single write path, e.g. totals from the template: `set({ totalFineWt }, 'system')`. */
  set(patch: Readonly<Record<string, unknown>>, source: InputSource = 'user'): WriteResult {
    return this.engine.setFields(patch, source);
  }

  /** Reveals every error; returns whether the form may be sent. */
  submit(): boolean {
    return this.engine.submit();
  }

  /**
   * Save / Search / F9: resolves every field's typed lookup text first, in Enter order. Stops at the first one that
   * can't be resolved, puts the cursor there (its message is shown) and answers false.
   */
  async flush(): Promise<boolean> {
    const contexts = this.contexts();
    const order = this.engine.focusOrder();
    const names = [...order, ...[...contexts.keys()].filter((n) => !order.includes(n))];
    for (const name of names) {
      const ctx = contexts.get(name);
      if (!ctx?.pending()) continue;
      if (!(await ctx.flush('submit'))) {
        this.focusField(name);
        return false;
      }
    }
    return true;
  }

  /**
   * Focus the first field in Enter order. false = nothing editable (e.g. Detail mode).
   * Before the (lazy) editors have loaded, the request is KEPT and carried out once the fields are drawn; true then
   * means "will do". See requestFocus().
   */
  focusFirst(): boolean {
    return this.requestFocus({ kind: 'first' });
  }

  focusLast(): boolean {
    return this.requestFocus({ kind: 'last' });
  }

  focusField(name: string): boolean {
    return this.requestFocus({ kind: 'field', name });
  }

  /** After a failed submit: put the cursor in the first field (Enter order) that shows an error. */
  focusFirstError(): boolean {
    return this.requestFocus({ kind: 'firstError' });
  }

  describe(): FormDescription {
    return this.engine.describe(this.resolveText);
  }

  // ---------------------------------------------------------------- template helpers

  protected editorType(name: string): Type<unknown> | undefined {
    return this.editorTypes().get(name);
  }

  protected isModified(name: string): boolean {
    return this.engine.modifiedFields().has(name);
  }

  protected isNumeric(def: FieldDef): boolean {
    // A lookup or option field may store a number (an id, a code), but what it shows is a name.
    return storageOf(def) === 'number' && !def.lookup && !def.options;
  }

  /** Detail-mode alignment: the field's own `align`, else numbers right, text left. */
  protected alignOf(def: FieldDef): string | null {
    const align = def.align ?? (this.isNumeric(def) ? 'end' : null);
    return align === 'end' ? 'flex-end' : align === 'center' ? 'center' : null;
  }

  /** "Changed from …": the value the field had when the form was loaded, as the formatter shows it. */
  protected initialText(def: FieldDef): string {
    const text = this.format(def, this.initial()[def.name], this.initial());
    return text === '' ? '—' : text;
  }

  /** Detail mode text through the formatter registry. Secrets are never shown. */
  protected displayText(def: FieldDef, value: unknown): string {
    return this.format(def, value, this.value());
  }

  private format(def: FieldDef, value: unknown, row: Readonly<Record<string, unknown>>): string {
    if (def.secret) return value === null || value === undefined || value === '' ? '' : '••••••';
    const format = this.registry.formatterFor(def);
    // The row lets e.g. a lookup show its display field (party name) instead of the stored id.
    return format ? format(value, def, row) : value === null || value === undefined ? '' : String(value);
  }

  // ---------------------------------------------------------------- internals

  private errorText(name: string): string | null {
    const e = this.engine.errorFor(name);
    if (!e) return null;
    return e.kind === 'server' ? e.message.text : this.resolveText(e.error.code, e.error.params);
  }

  private createContext(def: FieldDef): CfFieldContext {
    const engine = this.engine;
    const name = def.name;
    const base = `${this.uid}-${name}`;
    const source = computed(() => engine.sources()[name] ?? null);
    return {
      variant: 'form',
      ids: { input: `${base}-input`, label: `${base}-label`, message: `${base}-msg` },
      marker: computed(() => {
        const s = source();
        return s && MACHINE_SOURCES.has(s) ? (s as MachineSource) : null;
      }),
      confirm: () => engine.confirm(name),
      cancel: () => undefined, // Screen actions own form cancellation.
      def,
      value: computed(() => this.value()[name]),
      state: computed(() => engine.fieldStates().get(name)!),
      error: computed(() => this.errorText(name)),
      source,
      row: this.value.asReadonly(),
      set: (value, source = 'user') => engine.setField(name, value, source),
      setMany: (patch, source = 'user') => engine.setFields(patch, source),
      setError: (error) => engine.setEditorError(name, error),
      labelOf: (field) => {
        const other = this.entity().fields.find((f) => f.name === field);
        return this.resolveText(other?.label ?? field);
      },
      touch: () => {
        if (this.quietField === name) this.quietField = null; // left untouched after the form focused it
        else engine.markTouched(name);
      },
      next: (direction = 1) => this.moveFrom(name, direction),
      ...createEditorHooks(),
    };
  }

  private loadEditors(fields: readonly FieldDef[]): void {
    for (const def of fields) {
      let loader: CfEditorLoader | undefined = this.registry.editorFor(def);
      if (!loader) {
        loader = this.registry.editorFor({ ...def, type: 'text' });
        if (isDevMode()) console.warn(`cf-form: no editor for type '${def.type}' (field '${def.name}'), using 'text'.`);
      }
      if (!loader) {
        this.logError(new Error(`cf-form: no editors registered. Add provideCfBuiltIns() to the app providers.`), 'cf-form config');
        return;
      }
      const result = loader();
      const store = (type: Type<unknown>) => this.editorTypes.update((m) => new Map(m).set(def.name, type));
      if (result instanceof Promise) {
        const fail = (e: unknown) => {
          this.logError(e, `cf-form editor '${def.type}'`);
          this.failedEditors.update((s) => new Set(s).add(def.name));
        };
        void this.pendingTasks.run(() => result.then(store, fail));
      } else store(result);
    }
  }

  private onKeydown(e: KeyboardEvent): void {
    if (e.defaultPrevented || e.isComposing) return;
    const target = e.target as HTMLElement;
    const fieldEl = target.closest<HTMLElement>('[data-cf-field]');
    if (!fieldEl || !this.host.nativeElement.contains(fieldEl)) return;
    const name = fieldEl.dataset['cfField']!;
    if (this.quietField === name) this.quietField = null; // the user is working in it now
    const combo = shortcutFromEvent(e);
    const keys = this.keys();

    // Tab / Shift+Tab on typed lookup text: resolve it by the Tab rule first, then move like Enter (docs §6b).
    if (e.key === 'Tab' && !e.ctrlKey && !e.altKey && !e.metaKey && this.contexts().get(name)?.pending()) {
      e.preventDefault();
      e.stopPropagation();
      void this.flushThenMove(fieldEl, name, target, e.shiftKey ? -1 : 1);
      return;
    }

    if (keys.next.has(combo) || keys.prev.has(combo)) {
      if (!this.mayLeave(target, name)) return;
      e.preventDefault();
      e.stopPropagation(); // e.g. a closed mat-select would open on Enter
      this.move(fieldEl, name, target, keys.next.has(combo) ? 1 : -1);
    }
  }

  /**
   * Enter keeps its own meaning in a textarea (new line), on a button, in an open list, and in an
   * editor with pending text (cf-lookup resolving typed text before moving on, see ctx.claim()).
   */
  private mayLeave(target: HTMLElement, name: string): boolean {
    if (target instanceof HTMLTextAreaElement || target instanceof HTMLButtonElement) return false;
    if (this.contexts().get(name)?.pending()) return false;
    return target.closest('[aria-expanded="true"]') === null;
  }

  /** Tab: flush('tab'), then move, unless the lookup kept the cursor (a question) or the user clicked elsewhere. */
  private async flushThenMove(fieldEl: HTMLElement, name: string, target: HTMLElement, direction: 1 | -1): Promise<void> {
    const ctx = this.contexts().get(name);
    if (!ctx) return;
    // PendingTasks: the app (and whenStable in specs) counts the lookup round-trip as work in flight.
    const release = this.pendingTasks.add();
    try {
      const go = await ctx.flush('tab');
      if (go && target.ownerDocument.activeElement === target) this.move(fieldEl, name, target, direction);
    } finally {
      release();
    }
  }

  /** Next/previous input inside the same field (date → time), else the next field in Enter order. */
  private move(fieldEl: HTMLElement, name: string, target: HTMLElement, direction: 1 | -1): void {
    // Enter on a machine-filled value (AI, scale, barcode) is the person accepting it: confirm, then move on.
    if (direction === 1 && this.contexts().get(name)?.marker?.()) this.engine.confirm(name);
    const inputs = [...fieldEl.querySelectorAll<HTMLElement>('[data-cf-input]')];
    const index = inputs.indexOf(target.closest<HTMLElement>('[data-cf-input]')!);
    const sibling = index >= 0 ? inputs[index + direction] : undefined;
    if (sibling) {
      this.focusInput(sibling);
      return;
    }
    this.moveFrom(name, direction);
  }

  /** Next field in Enter order; past either end the TEMPLATE decides where focus goes (exitEnd/exitStart). */
  private moveFrom(name: string, direction: 1 | -1): void {
    const next = this.engine.nextFocusField(name, direction);
    if (next) this.focusFieldAt(next, direction === 1 ? 'first' : 'last');
    else if (direction === 1) this.exitEnd.emit();
    else this.exitStart.emit();
  }

  /**
   * Carries out a focus request now, or keeps it until the editors have loaded (they are lazy chunks, so on a fresh
   * screen the fields are not in the DOM yet). The kept request is dropped by a click, by a newer request, or when the
   * focus has moved elsewhere by the time the fields arrive. A key pressed while nothing has the focus does NOT drop
   * it: an impatient cashier on a slow PC still gets the cursor.
   */
  private requestFocus(wish: FocusWish): boolean {
    if (this.ready()) {
      this.pendingFocus = null;
      return this.focusWish(wish);
    }
    if (!this.candidates(wish).length) return false;
    this.pendingFocus = { wish, from: this.host.nativeElement.ownerDocument.activeElement };
    return true;
  }

  private carryOutPendingFocus(): void {
    const pending = this.pendingFocus;
    if (!pending) return;
    this.pendingFocus = null;
    const doc = this.host.nativeElement.ownerDocument;
    const active = doc.activeElement;
    // Focus moved meanwhile (keyboard, another part of the screen): leave it there. The element that had the focus
    // may also have been removed (the previous screen), which leaves the focus on body: that is not a move.
    if (active && active !== pending.from && active !== doc.body) return;
    this.focusWish(pending.wish);
  }

  /** Fields to try, in order: the target worked out NOW, then the next ones (an editor may have failed to load). */
  private candidates(wish: FocusWish): readonly string[] {
    const order = this.engine.focusOrder();
    switch (wish.kind) {
      case 'first':
        return order;
      case 'last':
        return [...order].reverse();
      case 'field': {
        const index = order.indexOf(wish.name);
        return index < 0 ? [] : order.slice(index);
      }
      case 'firstError':
        return order.filter((f) => this.engine.errorFor(f));
    }
  }

  private focusWish(wish: FocusWish): boolean {
    const which = wish.kind === 'last' ? 'last' : 'first';
    const name = this.candidates(wish).find((f) => this.focusFieldAt(f, which));
    // The form, not the user, chose this field: leaving it untouched by mouse is not a touch (see quietField).
    if (name !== undefined) this.quietField = this.engine.isTouched(name) ? null : name;
    return name !== undefined;
  }

  /** A pointerdown inside the auto-focused field is the user working in it: its blur counts as a touch again. */
  private claimQuietField(target: EventTarget | null): void {
    const name = target instanceof Element ? target.closest('[data-cf-field]')?.getAttribute('data-cf-field') : null;
    if (name && name === this.quietField && this.host.nativeElement.contains(target as Node)) this.quietField = null;
  }

  private focusFieldAt(name: string, which: 'first' | 'last'): boolean {
    const fieldEl = this.host.nativeElement.querySelector<HTMLElement>(`[data-cf-field="${name}"]`);
    const inputs = fieldEl ? [...fieldEl.querySelectorAll<HTMLElement>('[data-cf-input]')] : [];
    const target = which === 'first' ? inputs[0] : inputs[inputs.length - 1];
    return target ? this.focusInput(target) : false;
  }

  /** Focuses the element, or its focusable part (checked radio, the checkbox's input, …). */
  private focusInput(el: HTMLElement): boolean {
    const focusable = el.matches(FOCUSABLE)
      ? el
      : (el.querySelector<HTMLElement>('input:checked') ?? el.querySelector<HTMLElement>(FOCUSABLE));
    focusable?.focus();
    return !!focusable;
  }
}
