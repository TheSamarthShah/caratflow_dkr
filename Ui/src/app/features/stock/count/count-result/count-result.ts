import { DOCUMENT } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { Decimal, formatNumber, GridQuery } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { SessionService } from '../../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../../core/data/api-failure';
import { istTime } from '../../../../core/data/ist-time';
import { MessageService } from '../../../../core/services/message.service';
import { PageTitle } from '../../../../core/services/page-title';
import { MsgEnPipe } from '../../../../shared/pipes/msg-en.pipe';
import { MsgPipe } from '../../../../shared/pipes/msg.pipe';
import { printNode } from '../../../../shared/print-node';
import { CountApi, CountDto, CountPiece, CountTotal } from '../count-api';
import { COUNT_PIECES_GRID } from '../count.defs';

export const RESULT_KEYS = { print: 'Ctrl+P', counts: 'Alt+O', retry: 'Alt+R' };
/** The tabs, in the order one works through them; Alt+1 to Alt+8. */
export const COUNT_GROUPS = ['MISSING', 'TO_CHECK', 'UNEXPECTED', 'LEFT', 'TYPED', 'MOVED', 'FOUND', 'RELABELLED'] as const;
type Group = (typeof COUNT_GROUPS)[number];
/** The groups the print lists piece by piece. Found pieces are only there when they are marked typed or moved. */
const PRINT_GROUPS = ['MISSING', 'TO_CHECK', 'UNEXPECTED', 'LEFT', 'FOUND'] as const;
const PRINT_PAGE = 500;
type Text = (code: string, params?: Record<string, unknown>) => string;

type Row = Record<string, unknown>;
interface TotalLine { label: string; pieces: string; gross: string; net: string; fine: string }

/**
 * The result of one stock count (D20): totals per purity, then the pieces by group. An open count shows its numbers as of
 * now, and only to someone who may close it (the server sends them to nobody else).
 *
 * A count changes no stock. "Open piece" on a missing one goes to its tag with the Remove reason already written; the
 * person still decides, and presses Remove there.
 */
@Component({
  selector: 'app-count-result',
  imports: [CfBanner, CfGrid, CfStatusBar, MatIcon, MsgPipe, MsgEnPipe],
  templateUrl: './count-result.html',
  styleUrl: './count-result.scss',
})
export class CountResult {
  /** Route parameter. */
  readonly id = input.required<string>();

  private readonly api = inject(CountApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly pageTitle = inject(PageTitle);
  private readonly session = inject(SessionService);
  readonly registry = inject(ScreenActionRegistry);
  readonly resultKeys = RESULT_KEYS;
  readonly groups = COUNT_GROUPS;
  readonly def = COUNT_PIECES_GRID;
  readonly branch = this.session.session()?.branchName ?? '';

  readonly count = signal<CountDto | null>(null);
  readonly error = signal<string | null>(null);
  readonly loading = signal(false);
  readonly group = signal<Group>('MISSING');
  readonly query = signal<GridQuery>({ sort: [], filters: {}, match: 'all', page: { index: 0, size: 50 } });
  readonly rows = signal<readonly Row[]>([]);
  readonly total = signal(0);
  readonly loadingRows = signal(false);

  readonly printing = signal(false);
  readonly printed = signal<readonly { group: string; rows: readonly Row[] }[]>([]);

  readonly head = computed(() => this.headIn(this.text));
  /** The same head in English: the paper is English whatever the screen shows (D9). */
  readonly printHead = computed(() => this.headIn(this.english));
  /** Pieces per tab. */
  readonly sizes = computed<Record<Group, string> | null>(() => {
    const c = this.count();
    if (!c?.totals) return null;
    const of = (group: Group) => (group === 'TYPED' ? c.typed! : group === 'MOVED' ? c.moved! : group === 'RELABELLED' ? c.relabelled!
      : c.totals!.filter((t) => t.outcome === group).reduce((n, t) => n + t.pieces, 0));
    return Object.fromEntries(COUNT_GROUPS.map((g) => [g, whole(of(g))])) as Record<Group, string>;
  });
  /** One block per purity: fine weight only adds up within one. Expected is what was found plus what is missing. */
  readonly blocks = computed(() => this.blocksIn(this.text));
  readonly printBlocks = computed(() => this.blocksIn(this.english));

  private blocksIn(text: Text) {
    const totals = this.count()?.totals ?? [];
    return [...new Set(totals.map((t) => t.purityCode))].map((purity) => {
      const of = (...outcomes: string[]) => totals.filter((t) => t.purityCode === purity && outcomes.includes(t.outcome));
      const lines = (['FOUND', 'MISSING', 'TO_CHECK', 'UNEXPECTED', 'LEFT'] as const)
        .filter((o) => (purity !== null && (o === 'FOUND' || o === 'MISSING')) || of(o).length)
        .map((o) => this.line(`COUNT_GROUP_${o}`, of(o), purity !== null));
      return { purity: purity ?? text('COUNT_NO_DETAILS'), lines: purity === null ? lines : [this.line('COUNT_EXPECTED', of('FOUND', 'MISSING'), true), ...lines] };
    });
  }

  private headIn(text: Text) {
    const h = this.count()?.head;
    return h && {
      ...h, scope: h.categoryName ?? text('COUNT_WHOLE_BRANCH'), status: text(`COUNT_STATUS_${h.status}`), open: h.status === 'OPEN',
      started: text('COUNT_STARTED', { at: istTime(h.startedAt), by: h.startedBy }),
      ended: h.endedAt && text(h.status === 'CLOSED' ? 'COUNT_CLOSED_AT' : 'COUNT_CANCELLED_AT', { at: istTime(h.endedAt), by: h.endedBy }),
    };
  }

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['print', 'counts', 'retry']));

  private readonly grid = viewChild<CfGrid>('grid');
  private readonly paper = viewChild<ElementRef<HTMLElement>>('paper');
  /** Raised for every count asked for, and on leaving: a late answer is dropped. */
  private shown = 0;
  private request = 0;

  constructor() {
    const destroyRef = inject(DestroyRef);
    const always = signal(true);
    this.registry.register([
      // Always claimed: Ctrl+P never prints the screen.
      { id: 'print', label: 'BILL_PRINT', shortcut: RESULT_KEYS.print, enabled: always, run: () => this.print() },
      { id: 'counts', label: 'COUNTS_TITLE', shortcut: RESULT_KEYS.counts, enabled: always, run: () => { void this.router.navigate(['/stock/counts']); } },
      { id: 'retry', label: 'COUNT_RELOAD', shortcut: RESULT_KEYS.retry, enabled: computed(() => !this.loading()), run: () => { void this.load(Number(this.id())); } },
      ...COUNT_GROUPS.map((group, i) => ({
        id: `group${group}`, label: `COUNT_GROUP_${group}`, shortcut: `Alt+${i + 1}`, enabled: computed(() => !!this.sizes()), run: () => this.show(group),
      })),
    ], { destroyRef });
    effect(() => {
      const id = Number(this.id());
      untracked(() => {
        this.count.set(null);
        void this.load(id);
      });
    });
    effect(() => {
      const query = this.query();
      const group = this.group();
      if (!this.sizes()) return;
      untracked(() => void this.loadRows(group, query));
    });
    effect(() => this.pageTitle.show(this, this.text('COUNT_TITLE_NO', { no: this.id() })));

    // The browser's own print menu gives one line, never the screen (styles.scss, shared with the counter).
    const body = inject(DOCUMENT).body;
    body.classList.add('cf-bill-screen');
    effect(() => body.style.setProperty('--cf-print-fallback', JSON.stringify(this.text('COUNT_PRINT_USE_BUTTON'))));
    destroyRef.onDestroy(() => {
      this.shown++;
      this.request++;
      this.pageTitle.clear(this);
      body.classList.remove('cf-bill-screen');
      body.style.removeProperty('--cf-print-fallback');
    });
  }

  show(group: Group): void {
    this.group.set(group);
    this.query.set({ sort: [], filters: {}, match: 'all', page: { index: 0, size: this.query().page?.size ?? 50 } });
  }

  /** The piece itself. For a missing one of an ENDED count the Remove reason names the count, so both lists agree later. */
  open(row: Row): void {
    const tagId = row['tagId'];
    const head = this.count()?.head;
    if (!tagId || !head) return;
    const state = row['outcome'] === 'MISSING' && head.endedOn
      ? { removeReason: this.text('COUNT_REMOVE_REASON', { no: head.id, date: formatDateOnly(head.endedOn) }) } : {};
    void this.router.navigate(['/stock/tag', tagId], { state });
  }

  async print(): Promise<void> {
    const count = this.count();
    if (!count?.totals || this.printing()) return;
    const mine = this.shown;
    this.printing.set(true);
    this.error.set(null);
    try {
      const pieces: CountPiece[] = [];
      for (let index = 0, total = 1; pieces.length < total; index++) {
        const page = await this.api.pieces(count.head.id, null, { sort: [], page: { index, size: PRINT_PAGE } });
        if (mine !== this.shown) return; // gone to another screen: no print dialog over it
        pieces.push(...page.rows);
        total = page.total;
        if (!page.rows.length) break;
      }
      this.printed.set(PRINT_GROUPS.map((group) => ({ group, rows: pieces.filter((p) => p.outcome === group).map((p) => this.row(p, this.english)) })).filter((g) => g.rows.length));
      await new Promise<void>((resolve) => afterNextRender(() => resolve(), { injector: this.injector }));
      await printNode(this.paper()!.nativeElement);
    } catch (error) {
      if (mine === this.shown) this.error.set(this.failureText(error));
    } finally {
      this.printed.set([]);
      this.printing.set(false);
    }
  }

  private async load(id: number) {
    const mine = ++this.shown;
    this.loading.set(true);
    this.error.set(null);
    try {
      const count = await this.api.get(id);
      if (mine !== this.shown) return;
      this.count.set(count);
      if (count.totals) afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      if (mine === this.shown) this.error.set(this.failureText(error));
    } finally {
      if (mine === this.shown) this.loading.set(false);
    }
  }

  private async loadRows(group: Group, query: GridQuery) {
    const mine = ++this.request;
    this.loadingRows.set(true);
    try {
      const page = await this.api.pieces(Number(this.id()), group, query);
      if (mine !== this.request) return;
      this.rows.set(page.rows.map((p) => this.row(p)));
      this.total.set(page.total);
    } catch (error) {
      if (mine === this.request) this.error.set(this.failureText(error));
    } finally {
      if (mine === this.request) this.loadingRows.set(false);
    }
  }

  private line(label: string, totals: readonly CountTotal[], weights: boolean): TotalLine {
    const sum = (f: 'grossWt' | 'netWt' | 'fineWt') =>
      weights ? formatNumber(totals.reduce((s, t) => s.plus(Decimal.from(t[f])!), Decimal.ZERO).toNumber(), 3) : '';
    return { label, pieces: whole(totals.reduce((n, t) => n + t.pieces, 0)), gross: sum('grossWt'), net: sum('netWt'), fine: sum('fineWt') };
  }

  private row(p: CountPiece, text: Text = this.text): Row {
    const weight = (w: number | null) => (w === null ? '' : formatNumber(w, 3));
    return {
      ...p, note: this.note(p, text), estimates: p.estimates ?? '',
      movement: p.movementType && [text(`COUNT_MOVE_${p.movementType}`), istTime(p.movementAt!), p.movementBy].filter(Boolean).join(' · '),
      scanned: p.scannedAt && [istTime(p.scannedAt), p.scannedBy].filter(Boolean).join(' · '),
      gross: weight(p.grossWt), net: weight(p.netWt), fine: weight(p.fineWt),
    };
  }

  /** Why the piece is in its group, what happened to it since, and its marks. */
  private note(p: CountPiece, text: Text): string {
    const params = { no: p.movementBillNo ?? '', reason: p.movementReason ?? '' };
    return [
      // A sold piece still in the shop is normal when the customer collects it later.
      p.why && text(p.outcome === 'UNEXPECTED' && p.why === 'SOLD' ? 'COUNT_ANSWER_SOLD' : `COUNT_WHY_${p.why}`, params),
      p.outcome === 'FOUND' && p.moved && text('COUNT_WHY_MOVED'),
      p.sinceType && text('COUNT_SINCE', {
        what: [text(`COUNT_MOVE_${p.sinceType}`), p.sinceBillNo, p.sinceAt && istTime(p.sinceAt)].filter(Boolean).join(' · '),
      }),
      p.typed && text('COUNT_TYPED'),
      // D26. For a missing piece from the first label on; for a found one only when there was a second.
      p.labelPrints && p.labelLastAt && p.labelPrints >= (p.outcome === 'FOUND' ? 2 : 1) && (p.outcome === 'FOUND' || p.outcome === 'MISSING')
        && text('COUNT_LABELS', { n: p.labelPrints, at: istTime(p.labelLastAt), by: p.labelLastBy ?? '' }),
    ].filter(Boolean).join(' ');
  }

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.unknown || !failure.messages.length
      ? this.text('COUNT_NO_ANSWER') : failure.messages.map((m) => m.text).join(' '));
  }

  // Arrow functions (not methods): passed around as values, they keep `this`.
  private readonly text: Text = (code, params) => this.messages.resolve(code, params).text;
  private readonly english: Text = (code, params) => this.messages.resolveEnglish(code, params);
}

const whole = (n: number): string => formatNumber(n, 0);
