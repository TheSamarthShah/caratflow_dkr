import { CdkConnectedOverlay, CdkOverlayOrigin } from '@angular/cdk/overlay';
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
  OnInit,
  PendingTasks,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { MatIcon } from '@angular/material/icon';
import { normalizeShortcut, shortcutFromEvent } from '@cf/ui/actions';
import {
  CF_ERROR_LOGGER,
  CF_KEYMAP,
  CF_LOOKUP_SOURCE,
  CF_TEXT_RESOLVER,
  CfFieldContext,
  CfLookupResult,
  ValidationCodes,
  valuesEqual,
} from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfConfirmChip } from '../confirm-chip/confirm-chip';
import { CfLookupDialog, CfLookupDialogData } from './lookup-dialog/cf-lookup-dialog';
import {
  isEmptyValue,
  lookupClearPatch,
  lookupDisplayField,
  lookupParams,
  lookupPatch,
  missingParamFields,
} from './lookup-fields';

type Row = Record<string, unknown>;

/** Wait this long after the last keystroke before searching (fast typists send one request, not five). */
export const LOOKUP_DEBOUNCE_MS = 250;
/** Type-ahead shows at most this many matches; the F2 dialog is for everything else. */
export const LOOKUP_TYPEAHEAD_SIZE = 10;

let nextId = 0;

/** Splits `text` around every case-insensitive occurrence of `query` (no regex, so typed symbols are safe). */
export function highlightParts(text: string, query: string): { text: string; match: boolean }[] {
  if (!query) return [{ text, match: false }];
  const parts: { text: string; match: boolean }[] = [];
  const lower = text.toLocaleLowerCase();
  const q = query.toLocaleLowerCase();
  let from = 0;
  for (let at = lower.indexOf(q); at >= 0 && q.length > 0; at = lower.indexOf(q, from)) {
    if (at > from) parts.push({ text: text.slice(from, at), match: false });
    parts.push({ text: text.slice(at, at + q.length), match: true });
    from = at + q.length;
  }
  if (from < text.length) parts.push({ text: text.slice(from), match: false });
  return parts;
}

/**
 * Search-as-you-type lookup (docs/cf-ui-design.md §6b). Registered as the 'lookup' editor, and usable on
 * its own with any CfFieldContext. Fastest path first:
 *   1. exact code + Enter → resolves directly (no list), fills the field and moves on
 *   2. type-ahead → debounced top-10 list; ↑/↓ + Enter pick
 *   3. F2 / search icon → full dialog
 * A pick writes the value AND every mapped field in ONE ctx.setMany(patch, 'lookup').
 * Editing the text after a pick clears them all again. Unresolved text on blur → LOOKUP_NOT_FOUND.
 *
 * The one deliberate exception to "components never call APIs": it SEARCHES through the injected
 * CfLookupSource. It never saves anything.
 */
@Component({
  selector: 'cf-lookup',
  imports: [MatIcon, CdkOverlayOrigin, CdkConnectedOverlay, CfTextPipe, CfConfirmChip],
  templateUrl: './cf-lookup.html',
  styleUrl: './cf-lookup.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfLookup implements OnInit {
  readonly ctx = input.required<CfFieldContext>();

  private readonly source = inject(CF_LOOKUP_SOURCE, { optional: true });
  private readonly dialog = inject(MatDialog);
  private readonly t = inject(CF_TEXT_RESOLVER);
  private readonly logError = inject(CF_ERROR_LOGGER);
  private readonly pendingTasks = inject(PendingTasks);
  private readonly injector = inject(Injector);
  private readonly lookupKeys = new Set(inject(CF_KEYMAP).lookup.map(normalizeShortcut));
  private readonly input = viewChild.required<ElementRef<HTMLInputElement>>('input');

  protected readonly listId = `cf-lookup-list-${nextId++}`;
  protected readonly lookup = computed(() => this.ctx().def.lookup ?? null);
  private readonly displayTarget = computed(() => lookupDisplayField(this.ctx().def));

  /** Display text learnt from a pick or from source.resolve(), for when no mapped field holds it. */
  private readonly known = signal<{ value: unknown; text: string } | null>(null);

  /** Text for the STORED value: the mapped display field, else what we learnt, else the raw value. */
  protected readonly storedText = computed(() => {
    const value = this.ctx().value();
    if (isEmptyValue(value)) return '';
    const target = this.displayTarget();
    const shown = target ? this.ctx().row()[target] : undefined;
    if (!isEmptyValue(shown)) return String(shown);
    const known = this.known();
    return known && valuesEqual(known.value, value) ? known.text : String(value);
  });

  /**
   * What the input shows. linkedSignal = a writable signal that resets whenever `storedText` changes
   * (a pick, a reset, an AI write), while typing overrides it locally in between.
   */
  protected readonly text = linkedSignal(() => this.storedText());
  /** Typed text that is not (yet) a resolved pick. */
  protected readonly pending = computed(() => this.text() !== this.storedText());

  protected readonly open = signal(false);
  protected readonly results = signal<readonly Row[]>([]);
  protected readonly active = signal(-1);
  protected readonly searching = signal(false);
  protected readonly panelWidth = signal(0);

  protected readonly missing = computed(() => {
    const lookup = this.lookup();
    return lookup ? missingParamFields(lookup, this.ctx().row()) : [];
  });
  /** "Select Metal first": shown instead of the hint while a required param is empty. */
  protected readonly blockedHint = computed(() => {
    const missing = this.missing();
    if (!missing.length) return null;
    const ctx = this.ctx();
    return this.t('CF_LOOKUP_NEEDS', { fields: missing.map((f) => ctx.labelOf(f)).join(', ') });
  });
  /** Typed text must be resolved before moving on: hosts leave Enter to us (reported through ctx.claim). */
  protected readonly ownsEnter = computed(() => this.pending() && this.text().trim() !== '');

  private seq = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private releaseTimer: (() => void) | undefined;
  private dialogOpen = false;

  constructor() {
    // Edit/Detail load without a mapped display field: ask the source ONCE for the text of the stored id.
    effect(() => {
      const value = this.ctx().value();
      const lookup = this.lookup();
      if (!lookup || isEmptyValue(value) || this.displayTarget()) return;
      const known = untracked(() => this.known());
      if (known && valuesEqual(known.value, value)) return;
      untracked(() => this.resolveText(value));
    });
    inject(DestroyRef).onDestroy(() => this.cancelDebounce());
  }

  ngOnInit(): void {
    const ctx = this.ctx();
    // The host learns about unresolved text (blocks Save, leaves Enter to us) and can resolve it on Tab or
    // on an Enter that ended a scan burst. flush() resolves WITHOUT moving: the host moves itself.
    ctx.claim({
      pending: computed(() => (this.ownsEnter() ? this.text() : '')),
      flush: () => this.resolveTyped(false),
    });
    // Opened from a grid cell: by the lookup shortcut → the dialog (once the input exists, so a cancel can
    // refocus it); by typing (or a scanned code) → that text, searched like typing.
    const start = ctx.start;
    if (start && this.lookupKeys.has(normalizeShortcut(start.key))) {
      afterNextRender(() => this.openDialog(), { injector: this.injector });
    } else if (start?.text) this.typeText(start.text);
  }

  // ---------------------------------------------------------------- events

  protected onInput(event: Event): void {
    this.typeText((event.target as HTMLInputElement).value);
  }

  private typeText(text: string): void {
    const ctx = this.ctx();
    const lookup = this.lookup();
    if (!lookup) return;
    // Editing after a pick: forget the pick everywhere first (value + mapped fields), then keep the typing.
    if (!isEmptyValue(ctx.value())) ctx.setMany(lookupClearPatch(ctx.def.name, lookup), 'lookup');
    this.text.set(text);
    ctx.setError(null);
    this.scheduleSearch();
  }

  protected onKeydown(e: KeyboardEvent): void {
    if (e.defaultPrevented || e.isComposing) return;
    if (this.lookupKeys.has(shortcutFromEvent(e))) {
      e.preventDefault(); // also keeps any screen-level F2 action from firing
      e.stopPropagation();
      this.openDialog();
      return;
    }
    switch (e.key) {
      case 'ArrowDown':
      case 'ArrowUp': {
        e.preventDefault();
        const count = this.results().length;
        if (!this.open()) {
          if (count) this.show();
          else if (this.pending()) this.searchNow();
          return;
        }
        if (count) this.active.set((this.active() + (e.key === 'ArrowDown' ? 1 : count - 1)) % count);
        return;
      }
      case 'Escape':
        if (this.open()) {
          e.preventDefault();
          e.stopPropagation();
          this.close();
        }
        return;
      case 'Enter': {
        // cf-form leaves Enter to us only while the list is open or text is pending (see ownsEnter).
        if (e.shiftKey) {
          e.preventDefault();
          this.ctx().next(-1);
          return;
        }
        const row = this.open() ? this.results()[this.active()] : undefined;
        if (row) {
          e.preventDefault();
          this.select(row, true);
        } else if (this.ownsEnter()) {
          e.preventDefault();
          void this.resolveTyped(true);
        }
        return;
      }
    }
  }

  protected onBlur(): void {
    if (this.dialogOpen) return; // focus went to the F2 dialog, not away from the field
    this.close();
    this.cancelDebounce();
    const ctx = this.ctx();
    if (this.pending() && this.text().trim()) {
      ctx.setError({ code: ValidationCodes.lookupNotFound, params: { text: this.text().trim() } });
    } else if (this.pending()) {
      this.text.set(this.storedText()); // only whitespace typed: nothing to keep
      ctx.setError(null);
    }
    ctx.touch();
  }

  /** Mouse pick. mousedown + preventDefault keeps focus in the input, so no blur fires first. */
  protected onOptionMousedown(event: MouseEvent, row: Row): void {
    event.preventDefault();
    this.select(row, false);
  }

  protected cell(row: Row, field: string | undefined): string {
    const v = field ? row[field] : undefined;
    return isEmptyValue(v) ? '' : String(v);
  }

  /** The display text split around the typed text, so the list can show the match in bold. */
  protected highlight(text: string): { text: string; match: boolean }[] {
    return highlightParts(text, this.text().trim());
  }

  // ---------------------------------------------------------------- actions

  /** The pick: value + every mapped field in ONE write, then (keyboard) move on. */
  select(row: Row, moveOn: boolean): void {
    const ctx = this.ctx();
    const lookup = this.lookup();
    if (!lookup) return;
    this.seq++; // drop any search still in flight
    this.cancelDebounce();
    this.known.set({ value: row[lookup.valueField] ?? null, text: this.cell(row, lookup.displayField) });
    ctx.setMany(lookupPatch(ctx.def.name, lookup, row), 'lookup');
    this.text.set(this.storedText());
    ctx.setError(null);
    this.close();
    if (moveOn) ctx.next(1);
  }

  /** F2 / search icon: the full dialog. The pick comes back through select(). */
  openDialog(): void {
    const ctx = this.ctx();
    const lookup = this.lookup();
    if (!lookup || !ctx.state().editable || this.dialogOpen) return;
    if (!this.source) return this.reportMissingSource();
    if (this.missing().length) return;
    this.close();
    this.cancelDebounce();
    this.dialogOpen = true;
    const data: CfLookupDialogData = {
      lookup,
      source: this.source,
      title: ctx.def.label,
      text: this.pending() ? this.text().trim() : '',
      params: lookupParams(lookup, ctx.row()),
    };
    // restoreFocus false: after a pick we move to the NEXT field ourselves; on cancel we refocus the input.
    const ref = this.dialog.open<CfLookupDialog, CfLookupDialogData, Row>(CfLookupDialog, {
      data,
      width: '720px',
      maxWidth: '95vw',
      restoreFocus: false,
      autoFocus: 'first-tabbable',
    });
    ref.afterClosed().subscribe((row) => {
      this.dialogOpen = false;
      if (row) this.select(row, true);
      else this.input().nativeElement.focus();
    });
  }

  // ---------------------------------------------------------------- searching

  private scheduleSearch(): void {
    this.cancelDebounce();
    const lookup = this.lookup();
    const text = this.text().trim();
    if (!lookup || text.length < (lookup.minChars ?? 1) || this.missing().length) {
      this.seq++;
      this.results.set([]);
      this.close();
      return;
    }
    // PendingTasks: Angular counts the debounce as work in flight (tests' whenStable() waits for it).
    this.releaseTimer = this.pendingTasks.add();
    this.timer = setTimeout(() => {
      const release = this.releaseTimer;
      this.timer = this.releaseTimer = undefined;
      void this.typeahead(text).finally(() => release?.());
    }, LOOKUP_DEBOUNCE_MS);
  }

  private searchNow(): void {
    this.cancelDebounce();
    const text = this.text().trim();
    if (text) void this.pendingTasks.run(() => this.typeahead(text));
  }

  private async typeahead(text: string): Promise<void> {
    const result = await this.search(text, false, LOOKUP_TYPEAHEAD_SIZE);
    if (!result) return;
    this.results.set(result.rows.slice(0, LOOKUP_TYPEAHEAD_SIZE));
    this.active.set(result.rows.length ? 0 : -1);
    if (this.hasFocus()) this.show();
  }

  /**
   * Enter on typed text: exact code first (one row → pick and move on, no list),
   * then a normal search (one row → pick; several → list; none → LOOKUP_NOT_FOUND).
   * True when the field holds a final value afterwards (nothing was pending, or exactly one row matched).
   */
  private async resolveTyped(moveOn: boolean): Promise<boolean> {
    if (!this.ownsEnter()) return true;
    const lookup = this.lookup();
    const text = this.text().trim();
    if (!lookup || this.missing().length) return false;
    this.cancelDebounce();
    // add()/release, not run(): run() does not hand back the promise, and the caller needs the outcome.
    const release = this.pendingTasks.add();
    try {
      const exact = lookup.codeField ? await this.search(text, true, 2) : null;
      if (exact === undefined) return false; // superseded by newer typing
      const rows = exact?.rows.length ? exact.rows : (await this.search(text, false, LOOKUP_TYPEAHEAD_SIZE))?.rows;
      if (!rows || this.text().trim() !== text) return false;
      if (rows.length === 1) {
        this.select(rows[0], moveOn);
        return true;
      } else if (rows.length > 1) {
        this.results.set(rows.slice(0, LOOKUP_TYPEAHEAD_SIZE));
        this.active.set(0);
        this.show();
      } else {
        this.ctx().setError({ code: ValidationCodes.lookupNotFound, params: { text } });
        this.ctx().touch();
      }
    } finally {
      release();
    }
    return false;
  }

  /** undefined = superseded by a newer search or failed (logged); stale answers are dropped. */
  private async search(text: string, exact: boolean, size: number): Promise<CfLookupResult | undefined> {
    const lookup = this.lookup();
    if (!lookup) return undefined;
    if (!this.source) {
      this.reportMissingSource();
      return undefined;
    }
    const seq = ++this.seq;
    this.searching.set(true);
    try {
      const result = await this.source.search(lookup.id, {
        text,
        exact,
        params: lookupParams(lookup, this.ctx().row()),
        page: { index: 0, size },
      });
      return seq === this.seq ? result : undefined;
    } catch (e) {
      this.logError(e, `cf-lookup '${lookup.id}'`);
      return undefined;
    } finally {
      if (seq === this.seq) this.searching.set(false);
    }
  }

  private resolveText(value: unknown): void {
    const lookup = this.lookup();
    if (!lookup || !this.source) return;
    const source = this.source;
    void this.pendingTasks.run(async () => {
      try {
        const rows = await source.resolve(lookup.id, [value], lookupParams(lookup, this.ctx().row()));
        const row = rows.find((r) => valuesEqual(r[lookup.valueField], value));
        if (row && valuesEqual(this.ctx().value(), value)) {
          this.known.set({ value, text: this.cell(row, lookup.displayField) });
        }
      } catch (e) {
        this.logError(e, `cf-lookup '${lookup.id}' resolve`);
      }
    });
  }

  // ---------------------------------------------------------------- helpers

  private show(): void {
    // The list is at least as wide as the box (form) or the cell (grid).
    const field = this.input().nativeElement.closest('.cf-input, .cf-cell-editor') ?? this.input().nativeElement;
    this.panelWidth.set(field.getBoundingClientRect().width);
    this.open.set(true);
  }

  protected close(): void {
    this.open.set(false);
  }

  private hasFocus(): boolean {
    return this.input().nativeElement === this.input().nativeElement.ownerDocument.activeElement;
  }

  private cancelDebounce(): void {
    if (this.timer !== undefined) clearTimeout(this.timer);
    this.timer = undefined;
    this.releaseTimer?.();
    this.releaseTimer = undefined;
  }

  private reportMissingSource(): void {
    this.logError(new Error('cf-lookup: no CfLookupSource registered. Add provideCfLookupSource() to the app providers.'), 'cf-lookup');
  }
}
