import { DOCUMENT } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, signal, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, formatNumber, GridQuery } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { SessionService } from '../../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../../core/data/api-failure';
import { newUuid } from '../../../../core/data/uuid';
import { MessageService } from '../../../../core/services/message.service';
import { csvCell, downloadCsv } from '../../../../shared/csv-file';
import { MsgPipe } from '../../../../shared/pipes/msg.pipe';
import { ImportApi, ImportCheck, ImportResult, ImportSetup, ImportTotal } from '../import-api';
import { IMPORT_PROBLEMS_GRID } from '../import.defs';

export const IMPORT_KEYS = { choose: 'Alt+N', template: 'Alt+T', past: 'Alt+O', download: 'Alt+D', check: 'F8', run: 'F9' };
/** Refusals after which the shown check is worth nothing any more. */
const CHECK_IS_OLD = ['STOCK_IMPORT_CHECK_AGAIN', 'STOCK_IMPORT_ALREADY', 'STOCK_IMPORT_ALREADY_ELSEWHERE'];

/**
 * A new shop's stock from a CSV file (D25), in two steps. F8 checks: every problem, or the sums to compare with the old books.
 * Only a check without a problem lets F9 import, and a second, fresh F9 confirms.
 *
 * What is imported is what was checked: the bytes are read once, when the file is chosen, and the same ones are sent both
 * times; the server compares its fingerprint of the rows. Changing the file on the disk changes nothing here.
 */
@Component({
  selector: 'app-stock-import',
  imports: [CfBanner, CfGrid, CfStatusBar, MatIcon, MsgPipe],
  templateUrl: './stock-import.html',
  styleUrl: './stock-import.scss',
})
export class StockImport {
  private readonly api = inject(ImportApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly document = inject(DOCUMENT);
  private readonly confirm = inject(CfConfirm);
  private readonly session = inject(SessionService);
  private readonly branch = this.session.session()?.branchName ?? '';
  readonly registry = inject(ScreenActionRegistry);
  private readonly keys = inject(CF_KEYMAP);
  readonly importKeys = IMPORT_KEYS;
  readonly def = IMPORT_PROBLEMS_GRID;

  readonly setup = signal<ImportSetup | null>(null);
  readonly file = signal<{ name: string; bytes: ArrayBuffer } | null>(null);
  readonly check = signal<ImportCheck | null>(null);
  readonly result = signal<ImportResult | null>(null);
  readonly error = signal<string | null>(null);
  readonly busy = signal<'check' | 'import' | null>(null);
  /** The panel before importing. */
  readonly asking = signal(false);
  /** The import got no answer: it may be stored. */
  readonly unsure = signal(false);
  readonly query = signal<GridQuery>({ sort: [], filters: {}, match: 'all', page: { index: 0, size: 50 } });

  readonly columns = computed(() => {
    const s = this.setup();
    const codes = (list: ImportSetup['categories']) => list.map((c) => (c.name === c.code ? c.code : `${c.code} (${c.name})`)).join(', ');
    return s && {
      required: s.required.join(', '), all: s.columns.join(', '), limits: { rows: whole(s.maxRows), mb: s.maxBytes / 1024 / 1024 },
      lists: [
        { label: 'IMPORT_CATEGORIES', codes: codes(s.categories) }, { label: 'IMPORT_PURITIES', codes: codes(s.purities) },
        { label: 'IMPORT_STONE_TYPES', codes: codes(s.stoneTypes) },
      ],
    };
  });
  readonly outcome = computed(() => {
    const c = this.check();
    if (!c) return null;
    if (c.fingerprint) return { good: true, text: this.text('IMPORT_CHECKED_GOOD', { rows: whole(c.rows) }) };
    return { good: false, text: c.badRows ? this.text('IMPORT_CHECKED_BAD', { problems: whole(c.problemCount), rows: whole(c.badRows) }) : this.text('IMPORT_CHECKED_FILE_BAD') };
  });
  readonly problems = computed(() => (this.check()?.problems ?? []).map((p, n) => ({ ...p, n })));
  readonly problemsCut = computed(() => {
    const c = this.check();
    return c && c.problemCount > c.problems.length ? { shown: whole(c.problems.length), all: whole(c.problemCount) } : null;
  });
  /** A jump of the tag numbers can never be taken back: it stands apart from the other warnings. */
  readonly jumps = computed(() => (this.result() ? [] : this.check()?.warnings ?? []).filter((w) => w.important));
  readonly notes = computed(() => (this.result() ? [] : this.check()?.warnings ?? []).filter((w) => !w.important));
  readonly sums = computed(() => (this.result() ?? this.check())?.byPurity.map(sumLine) ?? []);
  readonly sumsTitle = computed(() => {
    const left = this.result() ? 0 : this.check()?.badRows ?? 0;
    return left ? this.text('IMPORT_SUMS_PARTLY', { n: whole(left) }) : this.text('IMPORT_SUMS');
  });
  readonly facts = computed(() => {
    const c = this.check();
    if (!c || this.result()) return [];
    return [
      c.oldestDate && c.newestDate && this.text('IMPORT_DATES', { from: formatDateOnly(c.oldestDate), to: formatDateOnly(c.newestDate) }),
      c.numbers.length && this.text('IMPORT_NEXT_NUMBERS', { numbers: c.numbers.map((n) => n.next).join(', ') }),
      c.emptyRows && this.text('IMPORT_EMPTY_ROWS', { n: whole(c.emptyRows) }),
    ].filter((t): t is string => !!t);
  });
  readonly done = computed(() => {
    const r = this.result();
    return r && this.text(r.alreadyDone ? 'IMPORT_DONE_EARLIER' : 'IMPORT_DONE', { no: r.id, n: whole(r.pieces) });
  });
  readonly question = computed(() => this.text('IMPORT_RUN_ASK', { n: whole(this.check()?.rows ?? 0), branch: this.branch }));
  /** Import only after a check without a problem, of the file that is shown. */
  readonly canImport = computed(() => !!this.file() && !!this.check()?.fingerprint && !this.busy() && !this.result());

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['choose', 'check', 'run', 'download', 'past']));

  private readonly picker = viewChild.required<ElementRef<HTMLInputElement>>('picker');
  private readonly chooseButton = viewChild.required<ElementRef<HTMLButtonElement>>('chooseButton');
  private readonly panel = viewChild<ElementRef<HTMLElement>>('panel');
  private readonly grid = viewChild<CfGrid>('grid');
  /** One key per good check: a repeated request is the same import. */
  private key = '';
  /** Raised with every new file, and on leaving: a late answer about an older file is dropped. */
  private shown = 0;
  private closePanel: (() => void) | null = null;

  constructor() {
    const destroyRef = inject(DestroyRef);
    const idle = computed(() => !this.busy());
    this.registry.register([
      { id: 'choose', label: 'IMPORT_CHOOSE', shortcut: IMPORT_KEYS.choose, enabled: idle, run: () => this.picker().nativeElement.click() },
      { id: 'template', label: 'IMPORT_TEMPLATE', shortcut: IMPORT_KEYS.template, enabled: computed(() => !!this.setup()), run: () => this.template() },
      { id: 'past', label: 'IMPORTS_TITLE', shortcut: IMPORT_KEYS.past, enabled: signal(true), run: () => { void this.router.navigate(['/stock/imports']); } },
      { id: 'check', label: 'IMPORT_CHECK', shortcut: IMPORT_KEYS.check, enabled: computed(() => !!this.file() && idle() && !this.result()), run: () => { void this.runCheck(); } },
      { id: 'run', label: 'IMPORT_RUN', shortcut: IMPORT_KEYS.run, enabled: this.canImport, releaseFirst: true, run: () => this.askOrRepeat() },
      { id: 'download', label: 'IMPORT_DOWNLOAD', shortcut: IMPORT_KEYS.download, enabled: computed(() => this.problems().length > 0), run: () => this.downloadProblems() },
    ], { destroyRef });
    const warn = (event: BeforeUnloadEvent) => { if (this.hasOpenImport()) event.preventDefault(); };
    const view = this.document.defaultView;
    view?.addEventListener('beforeunload', warn);
    destroyRef.onDestroy(() => {
      this.shown++;
      this.closePanel?.();
      view?.removeEventListener('beforeunload', warn);
    });
    afterNextRender(() => this.chooseButton().nativeElement.focus());
    void this.loadSetup();
  }

  /** Route guard: an import that is running, or without an answer, is not left without a word. */
  mayLeave(): boolean | Promise<boolean> {
    // An expired session goes to the sign-in page: that must not be held up.
    if (!this.hasOpenImport() || !this.session.accessToken()) return true;
    return this.confirm.ask({ title: 'IMPORT_LEAVE_TITLE', message: 'IMPORT_LEAVE', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
  }

  async choose(input: HTMLInputElement): Promise<void> {
    const file = input.files?.[0];
    if (!file) return; // the file window was closed: nothing changes
    // Nothing of the old file may stay on the screen, also when the new one can't be read.
    const mine = ++this.shown;
    this.file.set(null);
    this.clearCheck();
    this.result.set(null);
    this.unsure.set(false);
    this.error.set(null);
    const max = this.setup()?.maxBytes;
    try {
      if (max && file.size > max) return this.error.set(this.text('IMPORT_TOO_BIG', { mb: max / 1024 / 1024 }));
      const bytes = await file.arrayBuffer();
      if (mine === this.shown) this.file.set({ name: file.name, bytes });
    } catch {
      if (mine === this.shown) this.error.set(this.text('IMPORT_FILE_GONE'));
    } finally {
      input.value = ''; // else choosing the corrected file under the same name would be no change
    }
  }

  private async runCheck(): Promise<void> {
    const file = this.file();
    if (!file) return;
    const mine = this.shown;
    this.clearCheck();
    this.unsure.set(false);
    this.error.set(null);
    this.busy.set('check');
    try {
      const check = await this.api.check(file.bytes);
      if (mine !== this.shown) return;
      this.key = newUuid();
      this.check.set(check);
      if (check.problems.length) afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      if (mine === this.shown) this.error.set(this.failureText(error));
    } finally {
      this.busy.set(null);
    }
  }

  /** F9: asks first. After "no answer" it was confirmed already, and the same key can't import twice. */
  private askOrRepeat() {
    if (this.unsure()) return void this.runImport();
    this.asking.set(true);
    // A modal scope hides every other shortcut: only a fresh F9 imports and only Esc goes back.
    const unregister = this.registry.register([
      { id: 'confirmRun', label: 'IMPORT_RUN_AGAIN', enabled: signal(true), shortcut: IMPORT_KEYS.run, releaseFirst: true,
        run: () => { this.closePanel?.(); void this.runImport(); } },
      { id: 'cancelRun', label: 'BILL_BACK', enabled: signal(true), shortcut: this.keys.cancel, run: () => this.closePanel?.() },
    ], { modal: true });
    this.closePanel = () => {
      unregister();
      this.closePanel = null;
      this.asking.set(false);
    };
    afterNextRender(() => this.panel()?.nativeElement.focus(), { injector: this.injector });
  }

  private async runImport(): Promise<void> {
    const file = this.file();
    const fingerprint = this.check()?.fingerprint;
    if (!file || !fingerprint || this.busy()) return;
    const mine = this.shown;
    this.error.set(null);
    this.busy.set('import');
    try {
      const result = await this.api.import(file.bytes, this.key, fingerprint, file.name);
      if (mine !== this.shown) return;
      this.unsure.set(false);
      this.result.set(result);
    } catch (error) {
      if (mine !== this.shown) return;
      const failure = failureOf(error);
      this.unsure.set(failure.unknown);
      if (failure.messages.some((m) => CHECK_IS_OLD.includes(m.code))) this.clearCheck();
      this.error.set(failure.unknown ? [serverErrorText(failure), this.text('IMPORT_NO_ANSWER')].filter(Boolean).join(' ') : this.failureText(error));
    } finally {
      this.busy.set(null);
    }
  }

  private clearCheck() {
    this.closePanel?.();
    this.check.set(null);
    this.query.update((q) => ({ ...q, sort: [], filters: {}, page: { index: 0, size: q.page?.size ?? 50 } }));
  }

  private hasOpenImport(): boolean {
    return this.busy() === 'import' || this.unsure();
  }

  /** Only the header: an example row would be imported by somebody one day. */
  private template() {
    downloadCsv('stock-template.csv', `${this.setup()!.columns.join(',')}\r\n`, this.document);
  }

  private downloadProblems() {
    const head = ['IMPORT_ROW', 'IMPORT_COLUMN', 'IMPORT_VALUE', 'IMPORT_PROBLEM'].map((c) => this.text(c));
    const lines = [head, ...this.problems().map((p) => [p.row, p.column, p.value, p.text])];
    downloadCsv('stock-problems.csv', lines.map((l) => l.map(csvCell).join(',')).join('\r\n') + '\r\n', this.document);
  }

  private async loadSetup() {
    try {
      this.setup.set(await this.api.setup());
    } catch (error) {
      this.error.set(this.failureText(error));
    }
  }

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.unknown || !failure.messages.length
      ? this.text('IMPORT_NO_ANSWER') : failure.messages.map((m) => m.text).join(' '));
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}

const whole = (n: number): string => formatNumber(n, 0);
const sumLine = (t: ImportTotal) => ({
  purity: t.purityCode, pieces: whole(t.pieces), gross: formatNumber(t.grossWt, 3), net: formatNumber(t.netWt, 3), fine: formatNumber(t.fineWt, 3),
});
