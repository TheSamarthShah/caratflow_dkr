import { ChangeDetectionStrategy, Component, computed, DestroyRef, inject, PendingTasks, signal } from '@angular/core';
import { MatButton } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialogActions, MatDialogClose, MatDialogContent, MatDialogRef, MatDialogTitle } from '@angular/material/dialog';
import { MatFormField, MatLabel } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { MatCell, MatCellDef, MatColumnDef, MatHeaderCell, MatHeaderCellDef, MatHeaderRow, MatHeaderRowDef, MatRow, MatRowDef, MatTable } from '@angular/material/table';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { CF_ERROR_LOGGER, CfLookupSource, LookupColumn, LookupDef } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { provideCfFormFieldDefaults } from '../../form-field-defaults';

type Row = Record<string, unknown>;

export interface CfLookupDialogData {
  lookup: LookupDef;
  source: CfLookupSource;
  /** Field label code, used as the dialog title. */
  title: string;
  /** Text already typed in the field: the first search. */
  text: string;
  params: Record<string, unknown>;
}

/** Rows per dialog search. Paging and filters arrive with cf-grid (docs §6b: "a cf-grid, filters and paging"). */
export const LOOKUP_DIALOG_PAGE_SIZE = 20;
const DEBOUNCE_MS = 250;

let nextId = 0;

/**
 * Full lookup (F2 / search icon). A plain mat-table for now; it becomes a cf-grid later.
 * Keyboard: type to search, ↑/↓ move, Enter picks, Esc closes. Returns the picked row.
 */
@Component({
  selector: 'cf-lookup-dialog',
  imports: [
    MatDialogTitle,
    MatDialogContent,
    MatDialogActions,
    MatDialogClose,
    MatButton,
    MatFormField,
    MatLabel,
    MatInput,
    MatTable,
    MatColumnDef,
    MatHeaderCellDef,
    MatHeaderCell,
    MatCellDef,
    MatCell,
    MatHeaderRowDef,
    MatHeaderRow,
    MatRowDef,
    MatRow,
    CfTextPipe,
  ],
  // Outlined search field with a dynamic hint line (see provideCfFormFieldDefaults).
  viewProviders: [provideCfFormFieldDefaults()],
  templateUrl: './cf-lookup-dialog.html',
  styleUrl: './cf-lookup-dialog.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfLookupDialog {
  protected readonly data = inject<CfLookupDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject<MatDialogRef<CfLookupDialog, Row>>(MatDialogRef);
  private readonly logError = inject(CF_ERROR_LOGGER);
  private readonly pendingTasks = inject(PendingTasks);

  protected readonly tableId = `cf-lookup-dialog-${nextId++}`;
  protected readonly text = signal(this.data.text);
  protected readonly rows = signal<readonly Row[]>([]);
  protected readonly total = signal(0);
  protected readonly loading = signal(false);
  protected readonly active = signal(0);
  private readonly serverColumns = signal<readonly LookupColumn[]>([]);

  /** Server columns, or display + code when the source sends none. */
  protected readonly columns = computed<readonly LookupColumn[]>(() => {
    const cols = this.serverColumns();
    if (cols.length) return cols;
    const { displayField, codeField } = this.data.lookup;
    return [...(codeField ? [{ field: codeField, label: codeField }] : []), { field: displayField, label: displayField }];
  });
  protected readonly columnIds = computed(() => this.columns().map((c) => c.field));

  private seq = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private release: (() => void) | undefined;

  constructor() {
    // A MODAL scope with no actions: while this dialog is open, Ctrl+S / F10 can't save the screen beneath.
    const destroyRef = inject(DestroyRef);
    inject(ScreenActionRegistry).register([], { modal: true, destroyRef });
    destroyRef.onDestroy(() => this.cancelDebounce());
    void this.pendingTasks.run(() => this.search(this.text()));
  }

  protected onInput(event: Event): void {
    this.text.set((event.target as HTMLInputElement).value);
    this.cancelDebounce();
    this.release = this.pendingTasks.add();
    this.timer = setTimeout(() => {
      const release = this.release;
      this.timer = this.release = undefined;
      void this.search(this.text()).finally(() => release?.());
    }, DEBOUNCE_MS);
  }

  protected onKeydown(e: KeyboardEvent): void {
    const count = this.rows().length;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      if (count) this.active.set((this.active() + (e.key === 'ArrowDown' ? 1 : count - 1)) % count);
    } else if (e.key === 'Enter') {
      e.preventDefault();
      const row = this.rows()[this.active()];
      if (row) this.pick(row);
    }
  }

  protected pick(row: Row): void {
    this.ref.close(row);
  }

  protected cell(row: Row, field: string): string {
    const v = row[field];
    return v === null || v === undefined ? '' : String(v);
  }

  private async search(text: string): Promise<void> {
    const seq = ++this.seq;
    this.loading.set(true);
    try {
      const { lookup, source, params } = this.data;
      const result = await source.search(lookup.id, {
        text: text.trim(),
        params,
        page: { index: 0, size: LOOKUP_DIALOG_PAGE_SIZE },
      });
      if (seq !== this.seq) return;
      this.rows.set(result.rows);
      this.total.set(result.total);
      if (result.columns.length) this.serverColumns.set(result.columns);
      this.active.set(0);
    } catch (e) {
      this.logError(e, `cf-lookup-dialog '${this.data.lookup.id}'`);
    } finally {
      if (seq === this.seq) this.loading.set(false);
    }
  }

  private cancelDebounce(): void {
    if (this.timer !== undefined) clearTimeout(this.timer);
    this.timer = undefined;
    this.release?.();
    this.release = undefined;
  }
}
