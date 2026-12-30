import { Component, computed, DestroyRef, effect, inject, input, signal, untracked } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router, RouterLink } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { GridQuery } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfStatusBar } from '@cf/ui/shell';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { istTime } from '../../../core/data/ist-time';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { EstimatesState } from '../../sales/estimates/estimates.state';
import { PostedBillsState } from '../../sales/posted-bills/posted-bills.state';
import { SupplierListsState } from '../../purchases/supplier-lists.state';
import { SummaryApi, SummaryDayData, SummaryLine, SummaryLink, SummaryMessage, SummarySection } from '../summary-api';

export const SUMMARY_KEYS = { previous: 'Alt+B', next: 'Alt+F' };

const SECTIONS: readonly SummarySection[] = ['ATTENTION', 'LATE', 'DAY'];
const FIRST_PAGE: GridQuery = { sort: [], filters: {}, match: 'all', page: { index: 0, size: 50 } };

/**
 * One day's summary (D23, summary.view), made for a phone: one column, whole lines to tap, no grid. The server decides what is
 * said and in which order (the message is made of the same lines); this page puts it in words and links each line to its list.
 */
@Component({
  selector: 'app-summary-day',
  imports: [CfBanner, CfStatusBar, MatIcon, MsgPipe, RouterLink],
  templateUrl: './summary-day.html',
  styleUrl: './summary-day.scss',
})
export class SummaryDay {
  private readonly api = inject(SummaryApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly bills = inject(PostedBillsState);
  private readonly estimates = inject(EstimatesState);
  private readonly suppliers = inject(SupplierListsState);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = SUMMARY_KEYS;
  readonly branch = inject(SessionService).session()?.branchName ?? '';
  /** From the route (`summary/:day`), 'YYYY-MM-DD'; missing: the latest summary. */
  readonly day = input<string>();

  readonly data = signal<SummaryDayData | null>(null);
  readonly error = signal<string | null>(null);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['previous', 'next']));
  private request = 0;

  readonly view = computed(() => {
    const d = this.data();
    if (!d) return null;
    const lateDays = d.lateFrom && d.lateTo
      ? [...new Set([d.lateFrom, d.lateTo])].map(formatDateOnly).join(' – ') : '';
    return {
      title: formatDateOnly(d.day),
      written: d.writtenAt ? this.text(`SUMMARY_WRITTEN_${d.writtenBecause}`, { at: istTime(d.writtenAt) }) : null,
      missing: d.writtenAt ? null
        : d.overdue ? { kind: 'error' as const, text: this.text('SUMMARY_OVERDUE') }
        : { kind: 'info' as const, text: d.comesAt ? this.text('SUMMARY_NOT_YET', { at: d.comesAt }) : this.text('SUMMARY_NONE') },
      sections: SECTIONS.map((section) => ({
        section,
        title: this.text(`SUMMARY_SECTION_${section}`, { days: lateDays }),
        lines: d.lines.filter((l) => l.section === section).map((line) => ({
          text: this.lineText(line), link: line.link, route: routeOf(line.link),
          reason: line.code === 'SUMMARY_VOID' && line.link.id ? d.voidReasons[line.link.id] ?? null : null,
        })),
      })).filter((s) => s.lines.length),
      message: d.writtenAt ? this.messageView(d.message, d.sendOn) : null,
    };
  });

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'previous', label: 'SUMMARY_PREVIOUS_DAY', shortcut: this.keys.previous, enabled: computed(() => !!this.data()?.previous), run: () => this.go(this.data()?.previous) },
      { id: 'next', label: 'SUMMARY_NEXT_DAY', shortcut: this.keys.next, enabled: computed(() => !!this.data()?.next), run: () => this.go(this.data()?.next) },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    effect(() => {
      const day = this.day() ?? null;
      untracked(() => void this.load(day));
    });
  }

  /**
   * Before a line's link opens a list: hands the list the day (and "void" or "never billed") the way it remembers its own
   * filters, so the lists need no change. The other links name their document or day in the address.
   */
  prepare(link: SummaryLink): void {
    const days = { from: link.from, to: link.to };
    if (link.kind === 'BILLS') this.bills.save({ filters: days, query: FIRST_PAGE, openedId: null });
    else if (link.kind === 'VOIDS') this.bills.save({ filters: { ...days, status: 'VOID' }, query: FIRST_PAGE, openedId: null });
    else if (link.kind === 'ESTIMATES') this.estimates.save({ filters: { ...days, neverBilled: true }, query: FIRST_PAGE, openedId: null });
    else if (link.kind === 'SUPPLIER_PAYMENTS') this.suppliers.save('payments', { filters: { show: 'DAYS', ...days }, query: null, openedId: null });
    else if (link.kind === 'SUPPLIER_RETURNS') this.suppliers.save('returns', { filters: { show: 'ALL', ...days }, query: null, openedId: null });
    else if (link.kind === 'RETURNS_WAITING') this.suppliers.save('returns', { filters: { show: 'WAITING' }, query: null, openedId: null });
    else if (link.kind === 'SUPPLIER_CHEQUES') this.suppliers.save('payments', { filters: { show: 'CHEQUES' }, query: null, openedId: null });
    else if (link.kind === 'SUPPLIER_DUE') this.suppliers.save('due', { filters: { show: 'BILL', allBranches: false }, query: null, openedId: null });
  }

  private go(day: string | null | undefined): void {
    if (day) void this.router.navigate(['/summary', day]);
  }

  private async load(day: string | null): Promise<void> {
    const mine = ++this.request;
    try {
      const data = await this.api.day(day);
      if (mine !== this.request) return; // another day was asked for meanwhile
      this.data.set(data);
      this.error.set(null);
    } catch (error) {
      if (mine !== this.request) return;
      const failure = failureOf(error);
      this.data.set(null); // never one day's figures under another day's address
      this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('SUMMARY_LOAD_FAILED')));
    }
  }

  private lineText(line: SummaryLine): string {
    const list = line.list.map((part) => this.text(part.code, part.params)).join(', ');
    return this.text(line.code, { ...line.params, list, more: list ? ` (${list})` : '' });
  }

  private messageView(m: SummaryMessage | null, sendOn: boolean) {
    if (!m) return { text: this.text(sendOn ? 'SUMMARY_MESSAGE_NONE' : 'SUMMARY_MESSAGE_OFF'), bad: false, body: null };
    const at = m.nextTryAt ?? m.endedAt;
    return {
      text: this.text(`SUMMARY_MESSAGE_${m.status}`, { tries: m.tries, at: at ? istTime(at) : '' }),
      bad: m.status === 'GIVEN_UP' || m.status === 'UNKNOWN', body: m.body,
    };
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}

function routeOf(link: SummaryLink): string[] {
  switch (link.kind) {
    case 'BILL': return ['/sales/bill', String(link.id)];
    case 'BILLS':
    case 'VOIDS': return ['/sales/bills'];
    case 'ESTIMATES': return ['/sales/estimates'];
    case 'COUNT': return ['/stock/counts', String(link.id)];
    case 'CASH_DAY': return ['/cash/days', link.from];
    case 'CASH_DAYS': return ['/cash/days'];
    case 'SUMMARY': return ['/summary', link.from];
    case 'RECEIPT': return ['/udhaar/receipts', String(link.id)];
    case 'OWING': return ['/udhaar/owing'];
    case 'OLD_GOLD': return link.id ? ['/old-gold', String(link.id)] : ['/old-gold'];
    case 'OLD_GOLD_BATCH': return ['/old-gold/batches', String(link.id)];
    case 'OLD_GOLD_OUT': return ['/old-gold/batches'];
    case 'PURCHASE': return ['/purchases', String(link.id)];
    case 'PURCHASES': return ['/purchases'];
    case 'SUPPLIER_PAYMENT': return ['/purchases/payments', String(link.id)];
    case 'SUPPLIER_PAYMENTS':
    case 'SUPPLIER_CHEQUES': return ['/purchases/payments'];
    case 'SUPPLIER_DUE': return ['/purchases/due'];
    case 'SUPPLIER_RETURN': return ['/purchases/returns', String(link.id)];
    case 'SUPPLIER_RETURNS':
    case 'RETURNS_WAITING': return ['/purchases/returns'];
    case 'STOCK': return ['/stock'];
  }
}
