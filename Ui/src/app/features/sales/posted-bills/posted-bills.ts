import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, FieldMessage, formatNumber, GridQuery } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { firstValueFrom } from 'rxjs';
import { apiResponseOf } from '../../../core/data/api-error';
import { ApiService } from '../../../core/services/api.service';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { BILLS_FILTER_LAYOUT, BILLS_FILTERS, BILLS_GRID } from './posted-bills.defs';
import { PostedBillsState } from './posted-bills.state';

type Row = Record<string, unknown>;

/** C# InvoiceListItem. */
export interface PostedBillRow {
  id: number;
  invoiceNo: string;
  invoiceDate: string;
  custName: string | null;
  custPhone: string | null;
  items: number;
  netPayable: number;
  paymentModes: string | null;
  status: 'POSTED' | 'VOID';
  /** Still to be paid of a bill with a rest on udhaar, today (D24). Null: nothing is, or this user sees no accounts. */
  due?: number | null;
  /** Who posted it; never the person who voided it (null before migration 113). */
  postedBy: string | null;
  /** A VOID bill's void: when (an instant), by whom, why. */
  voidedAt?: string | null;
  voidedBy?: string | null;
  voidReason?: string | null;
  /** Copies printed before the void ("voided after N copies printed"). */
  copiesBeforeVoid?: number | null;
  /** The person who posted it voided it. */
  voidedByPoster?: boolean;
}

interface ModeTotal { mode: string; amount: number }
/** Money from and to customers' accounts of one mode (D24). */
interface ReceiptTotal { mode: string; in: number; out: number; count: number }

/**
 * C# InvoiceListResponse: the page, the sums of the dates (D18 "Posted bills list") and the dates the server used.
 * bills/netPayable: POSTED bills of those days; received: payments of bills of those days, also ones voided later;
 * refunded: refunds made on those days; drawer: received − refunded; voided: bills voided on those days.
 * cashHidden: the server left every CASH row out, and netPayable (minus the other modes it is the cash) (D21): this user may not see the day close's figures and the dates touch a
 * day that is not closed yet, so the strip would show the counter what the drawer should hold before the count.
 */
export interface PostedBillsResponse {
  rows: PostedBillRow[];
  sums: {
    bills: number; netPayable: number | null; received: ModeTotal[]; voided: number; refunded?: ModeTotal[] | null; drawer?: ModeTotal[] | null;
    cashHidden?: boolean;
    /** Of these bills, what was left on customers' accounts when they were posted (D24). */
    onUdhaar?: number;
    /** Receipts of those days, in the drawer above too. Null when a number, tag or HUID was searched. */
    receipts?: ReceiptTotal[] | null;
  };
  from: string | null;
  to: string | null;
  allDates: boolean;
}

const FIRST_PAGE: GridQuery = { sort: [], filters: {}, match: 'all', page: { index: 0, size: 50 } };

/** Keys of this screen only; the rest comes from CF_KEYMAP. */
export const BILLS_KEYS = { clear: 'Alt+C' };

/**
 * Posted bills of this branch: a filter form, a strip of sums and a server-mode grid. A hand-built template, like the
 * stock list, because of that strip: the server adds up bills and payments over the whole filter, from the same
 * snapshot as the page. Enter or a double click opens the bill; filters, page, sort and the opened row survive the
 * trip there and back (PostedBillsState).
 */
@Component({
  selector: 'app-posted-bills',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MatIcon, MsgPipe],
  templateUrl: './posted-bills.html',
  styleUrl: './posted-bills.scss',
})
export class PostedBills {
  private readonly api = inject(ApiService);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly state = inject(PostedBillsState);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly billsKeys = BILLS_KEYS;

  readonly filterEntity = BILLS_FILTERS;
  readonly filterLayout = BILLS_FILTER_LAYOUT;
  readonly def = BILLS_GRID;

  private readonly saved = this.state.restore();
  /** The form starts from the saved filters; `initial` is set once, so typing never fights it. */
  readonly filterInitial = signal<Row>(this.saved?.filters ?? {});
  readonly filterValue = signal<Row>({});
  /** The filters the rows and sums were asked for. Search copies the form here; paging and sorting keep them. */
  readonly applied = signal<Row>(this.saved?.filters ?? {});
  readonly query = signal<GridQuery>(this.saved?.query ?? FIRST_PAGE);
  readonly filterMessages = signal<readonly FieldMessage[]>([]);

  readonly rows = signal<readonly Row[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  /** Why the list could not be loaded, when no toast, dialog or filter message says it. The old rows stay. */
  readonly error = signal<string | null>(null);
  private readonly answer = signal<PostedBillsResponse | null>(null);

  /** The strip: bill count, net payable and each payment mode, en-IN with 2 decimals. */
  readonly sums = computed(() => {
    const sums = this.answer()?.sums;
    if (!sums) return null;
    return {
      bills: sums.bills,
      // Null when the cash is hidden (D21): net payable minus the other modes would be the cash.
      net: sums.netPayable === null ? null : formatNumber(sums.netPayable, 2),
      voided: sums.voided ?? 0,
      received: modeSums(sums.received),
      refunded: modeSums(sums.refunded ?? []),
      onUdhaar: sums.onUdhaar ? formatNumber(sums.onUdhaar, 2) : null,
      // Per mode, never added up: with the cash hidden (D21) a total minus UPI and card would be the cash.
      receipts: (sums.receipts ?? []).map((r) => ({
        mode: r.mode, label: `PAY_MODE_${r.mode}`, amount: formatNumber(r.in, 2), out: r.out ? formatNumber(r.out, 2) : null,
      })),
      // Only worth a line of its own when it is not simply what was received on bills.
      drawer: sums.refunded?.length || sums.receipts?.length ? modeSums(sums.drawer ?? []) : [],
      cashHidden: sums.cashHidden === true,
    };
  });
  /** The server's day(s), not this PC's clock; null when a number, tag or HUID searched every date. */
  readonly range = computed(() => {
    const a = this.answer();
    if (!a || a.allDates || !a.from || !a.to) return null;
    return a.from === a.to ? formatDateOnly(a.from) : `${formatDateOnly(a.from)} – ${formatDateOnly(a.to)}`;
  });
  readonly allDates = computed(() => this.answer()?.allDates ?? false);

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['search', 'clear']));
  readonly status = computed(() => [this.messages.resolve('CF_RECORD_COUNT', { count: this.total() }).text]);

  readonly form = viewChild.required<CfForm>('filters');
  private readonly grid = viewChild<CfGrid>('grid');

  /** Answers can arrive out of order (a quick second search): only the latest request may fill the screen. */
  private request = 0;
  /** The bill to select again once the restored page is back; null when there is none. */
  private reselect: number | null = this.saved?.openedId ?? null;
  private openedId: number | null = null;

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'search', label: 'BILLS_SEARCH', shortcut: this.keys.run, enabled: computed(() => !this.loading()), run: () => this.search() },
      { id: 'clear', label: 'BILLS_CLEAR', shortcut: BILLS_KEYS.clear, enabled: computed(() => !this.loading()), run: () => this.clear() },
      { id: 'reload', label: 'BILLS_RELOAD', enabled: computed(() => !this.loading()),
        run: () => void this.load(this.applied(), this.query()) },
      // Two parts, so F6 and Shift+F6 both go to the other one.
      { id: 'nextPart', label: 'ACTION_NEXT_PART', shortcut: this.keys.nextPart, enabled: signal(true), run: () => this.otherPart() },
      { id: 'prevPart', label: 'ACTION_PREV_PART', shortcut: this.keys.prevPart, enabled: signal(true), run: () => this.otherPart() },
    ], { destroyRef });

    destroyRef.onDestroy(() => this.state.save({ filters: this.applied(), query: this.query(), openedId: this.openedId }));

    effect(() => {
      const filters = this.applied();
      const query = this.query();
      untracked(() => void this.load(filters, query));
    });

    // A fresh list: the cursor waits in the first filter. A restored one focuses its row after the load instead.
    if (this.reselect === null) afterNextRender(() => this.form().focusFirst());
  }

  /** Search with the form as it is now, from the first page; the page size and sort stay. */
  async search(): Promise<void> {
    // Typed lookup text is resolved first; what can't be resolved keeps the cursor there with its message.
    if (!(await this.form().flush())) return;
    if (!this.form().submit()) {
      this.form().focusFirstError();
      return;
    }
    this.applied.set({ ...this.filterValue() });
    this.query.update((q) => ({ ...q, page: q.page ? { ...q.page, index: 0 } : q.page }));
  }

  /**
   * Empties every filter and searches again: today's bills, from the first page (page size and sort stay). A new
   * `initial` object makes cf-form start over from it; the cursor goes to the bill number, the usual errand.
   */
  clear(): void {
    this.filterInitial.set({});
    this.filterMessages.set([]);
    this.applied.set({});
    this.query.update((q) => ({ ...q, page: q.page ? { ...q.page, index: 0 } : q.page }));
    afterNextRender(() => this.form().focusField('number'), { injector: this.injector });
  }

  /**
   * The strip's "Voided" count: the same dates with the VOID filter, so the rows are exactly the bills counted (voided on
   * those days). The other filters stay.
   */
  showVoided(): void {
    const filters = { ...this.applied(), status: 'VOID' };
    this.filterInitial.set(filters);
    this.applied.set(filters);
    this.query.update((q) => ({ ...q, page: q.page ? { ...q.page, index: 0 } : q.page }));
  }

  /** F6 / Shift+F6: from the list to the filters, from anywhere else to the list (an empty list keeps the cursor). */
  private otherPart(): void {
    const inList = !!(document.activeElement as Element | null)?.closest('[data-cf-part="bills"]');
    if (inList) this.form().focusFirst();
    else this.grid()?.focusFirst();
  }

  /** Enter past the last filter searches. */
  filtersDone(): void {
    void this.search();
  }

  open(row: Row): void {
    this.openedId = Number(row['id']);
    void this.router.navigate(['/sales/bill', row['id']]);
  }

  private async load(filters: Row, query: GridQuery) {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const body = { ...filters, sort: query.sort, page: query.page };
      const res = await firstValueFrom(this.api.post<PostedBillsResponse>('sales/invoices/list', body));
      if (mine !== this.request) return;
      const data = res.data;
      this.answer.set(data ?? null);
      this.rows.set((data?.rows ?? []).map((r) => ({ ...r, paymentModes: this.modes(r.paymentModes), voidNote: this.voidNote(r) })));
      this.total.set(res.pagination?.totalCount ?? 0);
      this.error.set(null);
      this.filterMessages.set([]);
      this.selectAgain();
    } catch (error) {
      if (mine !== this.request) return;
      this.reselect = null;
      const messages = apiResponseOf(error)?.messages ?? [];
      const inline = messages.filter((m) => m.displayType === 'INLINE' && m.field);
      const rest = messages.filter((m) => !inline.includes(m));
      this.filterMessages.set(inline);
      // A toast or dialog already said why; a refused filter shows under its field. Anything else: the banner.
      if (this.messages.wasShown(error) || (inline.length && !rest.length)) this.error.set(null);
      else this.error.set(rest.length ? rest.map((m) => m.text).join(' ') : this.messages.resolve('CF_LOAD_FAILED').text);
      if (inline.length) afterNextRender(() => this.form().focusFirstError(), { injector: this.injector });
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  /** Back from a bill: put the cursor on it again if it is still on this page; if not, select nothing. */
  private selectAgain(): void {
    const id = this.reselect;
    if (id === null) return;
    this.reselect = null;
    if (!this.rows().some((r) => r['id'] === id)) return;
    afterNextRender(() => this.grid()?.focusCell(id, 'invoiceNo'), { injector: this.injector });
  }

  /**
   * The two signals for the owner (D18 "Void"): a bill voided after copies went to paper (the customer may hold one),
   * and one voided by the same person who posted it (nobody else saw it).
   */
  private voidNote(r: PostedBillRow): string {
    if (r.status !== 'VOID') return '';
    const notes: string[] = [];
    if (r.copiesBeforeVoid) notes.push(this.messages.resolve('BILLS_VOID_AFTER_COPIES', { n: r.copiesBeforeVoid }).text);
    if (r.voidedByPoster) notes.push(this.messages.resolve('BILLS_VOID_BY_POSTER').text);
    return notes.join(' · ');
  }

  /** "CARD, CASH" → the captions of those modes, in the user's language. */
  private modes(codes: string | null): string {
    return (codes ?? '').split(', ').filter(Boolean).map((c) => this.messages.resolve(`PAY_MODE_${c}`).text).join(', ');
  }
}

const modeSums = (list: readonly ModeTotal[]) =>
  list.map((r) => ({ mode: r.mode, label: `PAY_MODE_${r.mode}`, amount: formatNumber(r.amount, 2) }));
