import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, FieldMessage, GridQuery } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../../core/auth/permissions';
import { SessionService } from '../../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../../core/data/api-failure';
import { istTime } from '../../../../core/data/ist-time';
import { MessageService } from '../../../../core/services/message.service';
import { MsgPipe } from '../../../../shared/pipes/msg.pipe';
import { CountApi, CountListItem } from '../count-api';
import { COUNT_START, COUNT_START_LAYOUT, COUNTS_GRID } from '../count.defs';

type Row = Record<string, unknown>;

/** The stock counts of this branch (D20), and where one is started: Alt+N asks for the category, F9 starts. */
@Component({
  selector: 'app-count-list',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MatIcon, MsgPipe],
  templateUrl: './count-list.html',
  styleUrl: './count-list.scss',
})
export class CountList {
  private readonly api = inject(CountApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly startKey = 'F9';
  readonly canManage = inject(SessionService).can(Permission.stockCountManage);

  readonly def = COUNTS_GRID;
  readonly startEntity = COUNT_START;
  readonly startLayout = COUNT_START_LAYOUT;

  readonly query = signal<GridQuery>({ sort: [], filters: {}, match: 'all', page: { index: 0, size: 50 } });
  readonly rows = signal<readonly Row[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);

  readonly asking = signal(false);
  readonly starting = signal(false);
  readonly startValue = signal<Row>({});
  readonly startMessages = signal<readonly FieldMessage[]>([]);
  readonly startError = signal<string | null>(null);

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['newCount', 'start', 'reload']));
  readonly status = computed(() => [this.messages.resolve('CF_RECORD_COUNT', { count: this.total() }).text]);

  private readonly grid = viewChild<CfGrid>('grid');
  private readonly form = viewChild<CfForm>('start');
  /** Only the latest request may fill the screen. */
  private request = 0;
  private firstLoad = true;

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'reload', label: 'COUNT_RELOAD', shortcut: 'Alt+R', enabled: computed(() => !this.loading()), run: () => void this.load(this.query()) },
      ...(this.canManage ? [
        { id: 'newCount', label: 'COUNT_START', shortcut: this.keys.newRecord, enabled: computed(() => !this.asking()), run: () => this.ask() },
        { id: 'start', label: 'COUNT_START_NOW', shortcut: this.startKey, enabled: computed(() => this.asking() && !this.starting()), run: () => this.start() },
        { id: 'back', label: 'BILL_BACK', shortcut: this.keys.cancel, enabled: computed(() => this.asking() && !this.starting()), run: () => this.back() },
      ] : []),
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    effect(() => {
      const query = this.query();
      untracked(() => void this.load(query));
    });
  }

  open(row: Row): void {
    void this.router.navigate(['/stock/counts', row['id']]);
  }

  private ask() {
    this.startError.set(null);
    this.startMessages.set([]);
    this.asking.set(true);
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private back() {
    this.asking.set(false);
    afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
  }

  private async start(): Promise<void> {
    const form = this.form()!;
    // A half-typed category must not silently become "the whole branch".
    if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
    this.starting.set(true);
    this.startError.set(null);
    try {
      await this.api.start((this.startValue()['categoryId'] as number | null | undefined) ?? null);
      void this.router.navigate(['/stock/count']);
    } catch (error) {
      const inline = failureOf(error).messages.filter((m) => m.displayType === 'INLINE' && m.field);
      this.startMessages.set(inline);
      // After "no answer" the count may be open: pressing again then says so (STOCK_COUNT_ALREADY_OPEN).
      if (!inline.length) this.startError.set(this.failureText(error));
      void this.load(this.query());
    } finally {
      this.starting.set(false);
    }
  }

  private async load(query: GridQuery) {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const page = await this.api.list(query);
      if (mine !== this.request) return;
      this.rows.set(page.rows.map((c) => this.row(c)));
      this.total.set(page.total);
      this.error.set(null);
      if (this.firstLoad && !this.asking()) afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
      this.firstLoad = false;
    } catch (error) {
      if (mine === this.request) this.error.set(this.failureText(error));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  private row(c: CountListItem): Row {
    return {
      ...c, startedAt: istTime(c.startedAt), endedAt: c.endedAt && istTime(c.endedAt),
      category: c.categoryName ?? this.text('COUNT_WHOLE_BRANCH'), status: this.text(`COUNT_STATUS_${c.status}`),
      note: c.fromEarlierDay ? this.text('COUNT_FROM_EARLIER_DAY') : c.cancelReason,
    };
  }

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.unknown || !failure.messages.length
      ? this.text('COUNT_NO_ANSWER') : failure.messages.map((m) => m.text).join(' '));
  }

  private text(code: string): string {
    return this.messages.resolve(code).text;
  }
}
