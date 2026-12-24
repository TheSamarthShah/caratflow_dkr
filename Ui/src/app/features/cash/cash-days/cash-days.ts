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
import { istTime } from '../../../core/data/ist-time';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { CashApi, CashDayRow } from '../cash-api';
import { CASH_DAYS_FILTER, CASH_DAYS_FILTER_LAYOUT, CASH_DAYS_GRID } from '../cash.defs';

type Row = Record<string, unknown>;

export const DAYS_KEYS = { search: 'F9' };

/**
 * The days of this branch with their counts and differences (D21, cash.view). Blank dates: the last 31 days. Shows the FIRST
 * count's difference whenever there was more than one count, and how many entries came after the first count. Enter opens
 * the day (and its print).
 */
@Component({
  selector: 'app-cash-days',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './cash-days.html',
  styleUrl: './cash-days.scss',
})
export class CashDays {
  private readonly api = inject(CashApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = DAYS_KEYS;
  readonly filterEntity = CASH_DAYS_FILTER;
  readonly filterLayout = CASH_DAYS_FILTER_LAYOUT;
  readonly def = CASH_DAYS_GRID;

  readonly filter = signal<Row>({});
  readonly days = signal<readonly CashDayRow[]>([]);
  readonly rows = computed<readonly Row[]>(() => this.days().map((d) => this.row(d)));
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['search']));
  readonly status = computed(() => [this.messages.resolve('CF_RECORD_COUNT', { count: this.days().length }).text]);
  private readonly form = viewChild<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');
  private request = 0;

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'search', label: 'CASH_SEARCH', shortcut: this.keys.search, enabled: computed(() => !this.loading()), run: () => this.search() },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    void this.load(true);
  }

  open(row: Row): void {
    void this.router.navigate(['/cash/days', row['businessDay']]);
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
      const days = await this.api.days((f['from'] as string) || null, (f['to'] as string) || null);
      if (mine !== this.request) return;
      this.days.set(days);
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

  private row(d: CashDayRow): Row {
    const money = (v: number | null) => (v == null ? '' : formatNumber(v, 2));
    return {
      businessDay: d.businessDay,
      days: d.fromDay === d.businessDay ? formatDateOnly(d.businessDay) : `${formatDateOnly(d.fromDay)} – ${formatDateOnly(d.businessDay)}`,
      expected: d.expected, counted: d.counted, difference: d.difference, late: d.late,
      countsText: d.counts > 1 && d.firstDifference != null
        ? this.text('CASH_COUNTS_FIRST', { counts: d.counts, first: money(d.firstDifference) }) : String(d.counts),
      afterFirst: d.entriesAfterFirstCount,
      slips: [d.cardDiff != null ? `${this.text('CASH_CARD')} ${money(d.cardDiff)}` : '', d.upiDiff != null ? `${this.text('CASH_UPI')} ${money(d.upiDiff)}` : '']
        .filter(Boolean).join(' · '),
      reason: d.reason,
      closed: d.closedBy ? `${d.closedBy} · ${istTime(d.closedAt!)}` : this.text('CASH_NOT_CLOSED'),
    };
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
