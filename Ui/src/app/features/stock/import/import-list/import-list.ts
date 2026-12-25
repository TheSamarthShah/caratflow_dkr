import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { GridQuery } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { failureOf, serverErrorText } from '../../../../core/data/api-failure';
import { istTime } from '../../../../core/data/ist-time';
import { MessageService } from '../../../../core/services/message.service';
import { MsgPipe } from '../../../../shared/pipes/msg.pipe';
import { ImportApi, ImportListItem, ImportPiece } from '../import-api';
import { IMPORT_PIECES_GRID, IMPORTS_GRID } from '../import.defs';

type Row = Record<string, unknown>;

/** Past imports of this branch (D25); with an id in the route, the pieces that import brought in. There is no "undo". */
@Component({
  selector: 'app-import-list',
  imports: [CfBanner, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './import-list.html',
  styleUrl: './import-list.scss',
})
export class ImportList {
  /** Route parameter; missing on the list. */
  readonly id = input<string>();

  private readonly api = inject(ImportApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly backKey = 'Alt+O';

  readonly def = computed(() => (this.id() ? IMPORT_PIECES_GRID : IMPORTS_GRID));
  readonly title = computed(() => (this.id() ? this.text('IMPORT_TITLE_NO', { no: this.id() }) : this.text('IMPORTS_TITLE')));
  /** One level up: from the pieces to the list, from the list to the import page. */
  readonly backLabel = computed(() => (this.id() ? 'IMPORTS_TITLE' : 'IMPORT_TITLE'));
  readonly query = signal<GridQuery>({ sort: [], filters: {}, match: 'all', page: { index: 0, size: 50 } });
  readonly rows = signal<readonly Row[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['back', 'reload']));
  readonly status = computed(() => [this.text('CF_RECORD_COUNT', { count: this.total() })]);

  private readonly grid = viewChild<CfGrid>('grid');
  /** Only the latest request may fill the screen. */
  private request = 0;
  private first = true;

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'back', label: 'BILL_BACK', shortcut: this.backKey, enabled: signal(true), run: () => { void this.router.navigate([this.id() ? '/stock/imports' : '/stock/import']); } },
      { id: 'reload', label: 'COUNT_RELOAD', shortcut: 'Alt+R', enabled: computed(() => !this.loading()), run: () => { void this.load(this.id(), this.query()); } },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    effect(() => {
      const [id, query] = [this.id(), this.query()];
      untracked(() => void this.load(id, query));
    });
  }

  open(row: Row): void {
    if (!this.id()) void this.router.navigate(['/stock/imports', row['id']]);
    else if (row['tagId']) void this.router.navigate(['/stock/tag', row['tagId']]); // null: in another branch now
  }

  private async load(id: string | undefined, query: GridQuery) {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const page = id ? await this.api.pieces(Number(id), query) : await this.api.list(query);
      if (mine !== this.request) return;
      this.rows.set(page.rows.map((r) => ('tagNo' in r ? this.piece(r) : this.import(r))));
      this.total.set(page.total);
      this.error.set(null);
      if (this.first) afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
      this.first = false;
    } catch (error) {
      if (mine === this.request) this.error.set(this.failureText(error));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  private import(i: ImportListItem): Row {
    return { ...i, at: istTime(i.createdAt) };
  }

  private piece(p: ImportPiece): Row {
    return { ...p, statusText: this.text(p.status === 'OTHER_BRANCH' ? 'IMPORT_STATUS_OTHER_BRANCH' : `TAG_STATUS_${p.status}`) };
  }

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.unknown || !failure.messages.length
      ? this.text('COUNT_NO_ANSWER') : failure.messages.map((m) => m.text).join(' '));
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
