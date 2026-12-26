import { afterNextRender, Component, computed, DestroyRef, inject, Injector, signal, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { formatNumber } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { OldGoldApi, OldGoldBatch, OldGoldBatchList } from '../old-gold-api';
import { BATCH_FILTER, BATCH_GRID, BOOK_FILTER_LAYOUT } from '../old-gold.defs';

type Row = Record<string, unknown>;
export const BATCHES_KEYS = { search: 'F9' };

/**
 * Old gold that was sent out (D22, step 2). It opens with what is still out, whatever the day. Below, the melting loss per receiver over
 * the days: one bad melting can be chance, the same refiner losing more every time is not.
 */
@Component({
  selector: 'app-old-gold-batches',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './batches.html',
  styleUrl: './batches.scss',
})
export class OldGoldBatches {
  private readonly api = inject(OldGoldApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly filterEntity = BATCH_FILTER;
  readonly filterLayout = BOOK_FILTER_LAYOUT;
  readonly def = BATCH_GRID;

  readonly filter = signal<Row>({});
  readonly answer = signal<OldGoldBatchList | null>(null);
  readonly rows = computed<readonly Row[]>(() => (this.answer()?.batches ?? []).map((b) => ({ ...b, state: this.state(b) })));
  readonly receivers = computed(() => (this.answer()?.receivers ?? []).map((r) => ({
    name: r.name, batches: r.batches, expected: formatNumber(r.expectedWt, 3), back: formatNumber(r.backWt, 3), loss: formatNumber(r.lossWt, 3),
    percent: r.lossPercent == null ? '–' : formatNumber(r.lossPercent, 2),
  })));
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['search']));
  readonly status = computed(() => [this.text('CF_RECORD_COUNT', { count: this.rows().length })]);
  private readonly form = viewChild<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');
  private request = 0;

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'search', label: 'CASH_SEARCH', shortcut: BATCHES_KEYS.search, enabled: computed(() => !this.loading()), run: () => this.search() },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    void this.load(true);
  }

  open(row: Row): void {
    void this.router.navigate(['/old-gold/batches', row['id']]);
  }

  async search(): Promise<void> {
    const form = this.form();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    await this.load(false);
  }

  private async load(first: boolean): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const f = this.filter();
      const answer = await this.api.batches({ show: (f['show'] as 'OUT' | 'ALL') ?? 'OUT', from: (f['from'] as string) || null, to: (f['to'] as string) || null });
      if (mine !== this.request) return;
      this.answer.set(answer);
      this.error.set(null);
      if (first) afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      if (mine !== this.request) return;
      const failure = failureOf(error);
      this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('CASH_NO_ANSWER')));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  private state(b: OldGoldBatch): string {
    return b.outcome ? `${this.text(`OLD_GOLD_OUTCOME_${b.outcome}`)} · ${formatDateOnly(b.doneOn!)}` : this.text('OLD_GOLD_STILL_OUT');
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
