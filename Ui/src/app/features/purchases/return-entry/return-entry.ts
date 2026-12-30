import { DOCUMENT } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { cellKey, CF_KEYMAP, FieldMessage, formatNumber, RowKey } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { OneWrite } from '../../../core/data/one-write';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { typeLatin } from '../../../shared/latin-keys';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { ScanOutcome, ScanQueue, ScanResult } from '../../../shared/scan-queue';
import { amountInWords } from '../../sales/bill-print/amount-in-words';
import { moneyText } from '../../sales/bill-print/print-model';
import { dec, money } from '../../udhaar/udhaar-text';
import { PurchaseApi, ReturnLineInput, ReturnPiece, ReturnPreview, ReturnSupplier, SupplierReturnAnswer, SupplierReturnRequest } from '../purchase-api';
import { RETURN_FORM, RETURN_FORM_LAYOUT, RETURN_ROWS, RETURNABLE_LINES } from '../return.defs';

type Row = Record<string, unknown>;
export const RETURN_KEYS = { save: 'F9', retry: 'Alt+R', scan: 'F8' };
/** Typing settles for this long before the shares are asked for again. */
const PREVIEW_WAIT_MS = 200;
const NO_ROWS: readonly Row[] = [];
/** `lines[2].grossWt`, or `lines[2]` for the whole line. */
const LINE_PATH = /^lines\[(\d+)\](?:\.(\w+))?$/;

/**
 * Goods back to a supplier (D27 step 3). Tagged pieces are scanned, and the first one says whose return it is; pieces that never got a tag
 * come from their bill line (Enter in the lower list), and so do pieces that never arrived. Everything that goes is weighed: the tag's or the
 * bill's weight is shown only after a weight was typed.
 *
 * The server works out every share (its SQL has the only formula). The screen writes them as 'system'; an amount changed by hand stays.
 * F9 reads everything once more and shows pieces, weight and amount in words, a fresh F9 saves. The shares go along as shown: if one moved
 * meanwhile, nothing is saved.
 */
@Component({
  selector: 'app-supplier-return-entry',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './return-entry.html',
  styleUrl: './return-entry.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)' },
})
export class SupplierReturnEntry {
  /** `?supplier=9` from an account, with `&bill=4` from a bill: its lines come first. */
  readonly supplier = input<string>();
  readonly bill = input<string>();

  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly confirm = inject(CfConfirm);
  private readonly injector = inject(Injector);
  private readonly document = inject(DOCUMENT);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = RETURN_KEYS;
  readonly entity = RETURN_FORM;
  readonly layout = RETURN_FORM_LAYOUT;
  readonly def = RETURN_ROWS;
  readonly linesDef = RETURNABLE_LINES;
  readonly noRows = NO_ROWS;

  readonly initial = signal<Row>({});
  readonly value = signal<Row>({});
  readonly info = signal<ReturnSupplier | null>(null);
  readonly preview = signal<ReturnPreview | null>(null);
  readonly problem = signal<string | null>(null);
  /** What the last scan or Enter did not do, and why. */
  readonly refused = signal<string | null>(null);
  readonly checking = signal(false);
  readonly prompt = signal<{ title: string; words: string; lines: string[]; warnings: string[] } | null>(null);
  readonly queue = new ScanQueue((tagNo) => this.take(tagNo));
  readonly write = new OneWrite<SupplierReturnRequest>((field) => LINE_PATH.test(field) || field === 'supplierId' || field === 'note', () => this.text('BILL_NO_ANSWER'));
  readonly locked = computed(() => this.write.locked() || this.checking() || !!this.prompt());

  /** What the server says about the lines, by the grid's cells. */
  readonly cellErrors = signal<ReadonlyMap<string, FieldMessage>>(new Map());
  /** The same in words under the grid, whose cells show them only as a tooltip: "RG00001 · Ring 22K – Reason – Say why." */
  readonly problems = signal<readonly string[]>([]);
  readonly formMessages = computed(() => this.write.inline().filter((m) => !LINE_PATH.test(m.field ?? '')));

  private readonly form = viewChild.required<CfForm>('form');
  private readonly grid = viewChild.required<CfGrid>('grid');
  private readonly lineGrid = viewChild<CfGrid>('lineGrid');
  private readonly box = viewChild<ElementRef<HTMLInputElement>>('scan');
  private readonly promptPanel = viewChild<ElementRef<HTMLElement>>('promptPanel');

  /** The bill lines without tags, the bill we came from first. */
  readonly lineRows = computed<readonly Row[]>(() => {
    const mine = (billId: number) => (String(billId) === this.bill() ? 0 : 1);
    return [...(this.info()?.lines ?? [])].sort((a, b) => mine(a.billId) - mine(b.billId)).map((l) => ({
      ...l, what: `${l.lineNo}. ${l.categoryName} ${l.purityCode}`, marks: l.closed ? this.text('RETURN_LINE_CLOSED') : '',
    }));
  });
  readonly sums = computed(() => {
    const p = this.preview();
    return p && {
      pieces: p.pieces, missing: p.missingPieces || null, weight: formatNumber(p.grossWt, 3), goods: money(p.goodsAmount), gst: money(p.gstAmount), total: money(p.totalAmount),
      loss: dec(p.loss).isZero() ? null : money(p.loss),
    };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), this.prompt() ? ['confirmReturn', 'cancelReturn'] : ['retry', 'saveReturn', 'scanBox', 'nextPart']));

  private saveKey = newUuid();
  /** The grid has its inputs: before the first render it can't be read. */
  private readonly ready = signal(false);
  private stored = false;
  private gone = false;
  private request = 0;
  private previewNo = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private lastScan: Promise<ScanOutcome> | null = null;
  private closePrompt: (() => void) | null = null;
  /** The amounts as this screen wrote them, by row: any other value was typed and stays. */
  private readonly written = new Map<RowKey, { goodsAmount: number | null; gstAmount: number | null }>();
  /** The rows of the request that was sent last: `lines[2]` is the third of them. */
  private sentKeys: readonly RowKey[] = [];
  /** After the first F9 also what is still empty is marked. */
  private strict = false;

  constructor() {
    const destroyRef = inject(DestroyRef);
    const free = computed(() => !this.locked());
    this.registry.register([
      { id: 'saveReturn', label: 'RETURN_SAVE', shortcut: this.keys.save, enabled: computed(() => free() && this.info()?.isActive !== false), run: () => this.ask() },
      { id: 'scanBox', label: 'RETURN_SCAN', shortcut: this.keys.scan, enabled: free, run: () => this.focusBox() },
      {
        id: 'retry', label: 'BILL_RETRY', shortcut: this.keys.retry, enabled: computed(() => !this.write.busy() && (!!this.write.lost() || this.queue.stopped())),
        run: () => { void (this.write.lost() ? this.send(this.write.lost()!) : this.queue.retry()); },
      },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', shortcut: this.cfKeys.nextPart, enabled: free, run: () => this.part(1) },
      { id: 'prevPart', label: 'ACTION_PREV_PART', shortcut: this.cfKeys.prevPart, enabled: free, run: () => this.part(-1) },
    ], { destroyRef });
    destroyRef.onDestroy(() => {
      this.gone = true;
      this.request++;
      this.previewNo++;
      clearTimeout(this.timer);
      this.queue.clear();
      this.closePrompt?.();
    });

    effect(() => {
      const id = Number(this.supplier());
      untracked(() => { if (id) void this.start(id); });
    });
    const picked = computed(() => (typeof this.value()['supplierId'] === 'number' ? (this.value()['supplierId'] as number) : null));
    effect(() => {
      const id = picked();
      untracked(() => { if (id !== (this.info()?.supplierId ?? null)) void this.read(id); });
    });
    // A row more or less, or another weight or amount: ask for the shares again once typing settles.
    effect(() => {
      if (!this.ready()) return;
      const [rows, supplierId] = [this.grid().rows(), picked()];
      untracked(() => {
        if (!!this.value()['hasRows'] !== rows.length > 0) this.form().set({ hasRows: rows.length > 0 }, 'system');
        this.plan(supplierId);
      });
    });
    afterNextRender(() => {
      this.ready.set(true);
      if (!this.supplier()) this.focusBox();
    });
  }

  // ---- the supplier and his open lines ----

  private async start(id: number): Promise<void> {
    if (!(await this.read(id))) return;
    this.initial.set({ supplierId: id, supplierName: this.info()!.name });
    const fromBill = this.info()!.lines.some((l) => String(l.billId) === this.bill());
    afterNextRender(() => { if (!fromBill || !this.lineGrid()?.focusFirst()) this.focusBox(); }, { injector: this.injector });
  }

  private async read(id: number | null): Promise<boolean> {
    const mine = ++this.request;
    this.problem.set(null);
    if (id === null) {
      this.info.set(null);
      return false;
    }
    try {
      const info = await this.api.returnSupplier(id);
      if (mine !== this.request) return false;
      this.info.set(info);
      return true;
    } catch (error) {
      if (mine !== this.request) return false;
      this.info.set(null);
      this.problem.set(this.failureText(error));
      return false;
    }
  }

  // ---- scanning ----

  onKey(event: KeyboardEvent, box: HTMLInputElement): void {
    // A scan with a Hindi or Gujarati keyboard on still types Latin tag numbers (shared/latin-keys.ts).
    if (typeLatin(event, box)) return;
    if (event.key === 'Enter') {
      event.preventDefault();
      // Nothing in the box: on to the scales, the first piece without a weight.
      if (!this.sendText()) this.toScales();
    } else if (event.key === 'Tab' && !event.shiftKey && !event.ctrlKey && !event.altKey) {
      if (this.sendText()) event.preventDefault(); // some scanners end with Tab
    } else if (event.key === 'Escape' && box.value) {
      box.value = '';
      event.preventDefault();
      event.stopPropagation();
    }
  }

  /** A tag typed without Enter is never lost: whatever takes the cursor away sends it (docs/cf-ui-design.md §6b). */
  onBlur(): void {
    if (!this.gone && this.document.hasFocus() && this.document.visibilityState !== 'hidden') this.sendText();
  }

  addTyped(): void {
    this.sendText();
    this.focusBox();
  }

  private sendText(): boolean {
    const box = this.box()?.nativeElement;
    const tagNo = box?.value.trim();
    if (!box || !tagNo) return false;
    box.value = ''; // free for the next piece before anything is sent, and never sent twice
    this.refused.set(null);
    this.lastScan = this.queue.push(tagNo);
    return true;
  }

  /** ScanQueue's handler: one scan at a time, so the first piece decides the supplier for the second. */
  private async take(tagNo: string): Promise<ScanResult> {
    let piece: ReturnPiece;
    try {
      piece = await this.api.returnTag(tagNo, (this.value()['supplierId'] as number) ?? null);
    } catch (error) {
      if (failureOf(error).unknown) return 'keep';
      this.refused.set(this.failureText(error));
      return 'refused';
    }
    if (this.gone) return 'refused';
    const now = this.value()['supplierId'];
    if (typeof now === 'number' && now !== piece.supplierId) { // another supplier was picked while it was looked up
      this.refused.set(this.text('RETURN_TAG_OTHER_SUPPLIER', { no: piece.tagNo, supplier: piece.supplierName }));
      return 'refused';
    }
    if (this.grid().rows().some((r) => r['tagId'] === piece.tagId)) {
      this.refused.set(this.text('RETURN_TAG_TWICE', { no: piece.tagNo }));
      return 'refused';
    }
    if (typeof now !== 'number') this.form().set({ supplierId: piece.supplierId, supplierName: piece.supplierName }, 'system');
    this.grid().addRow({
      loose: false, tagId: piece.tagId, rowVersion: piece.rowVersion, pieces: 1, missing: false, bill: piece.supplierBillNo ?? this.text('RETURN_NO_BILL'),
      what: [piece.tagNo, piece.huids, `${piece.categoryName} ${piece.purityCode}`].filter(Boolean).join(' · '),
    }, 'system');
    return 'added';
  }

  private focusBox(): void {
    this.box()?.nativeElement.focus();
  }

  private toScales(): void {
    const grid = this.grid();
    const next = grid.rows().find((r) => r['grossWt'] == null);
    if (next) grid.focusCell(grid.keyOf(next)!, 'grossWt');
  }

  // ---- pieces without a tag ----

  /**
   * Enter on a bill line: all pieces that are left go into the list. Once more: the pieces the first row leaves over, as the other kind
   * (some go back, some never came). When nothing is left over it only says so: Enter pressed twice adds nothing.
   */
  addLine(line: Row): void {
    if (this.locked()) return;
    this.refused.set(null);
    const there = this.grid().rows().filter((r) => r['billLineId'] === line['billLineId']);
    const left = there.reduce((n, r) => n - Number(r['pieces'] ?? 0), Number(line['piecesLeft']));
    if (there.length > 1 || left <= 0) return this.refused.set(this.text('RETURN_LINE_TWICE', { line: line['what'] }));
    const key = this.grid().addRow({
      loose: true, billLineId: line['billLineId'], what: line['what'], bill: line['supplierBillNo'], pieces: left, missing: there.length ? !there[0]['missing'] : false,
    }, 'system');
    if (key !== undefined) afterNextRender(() => this.grid().focusCell(key, 'pieces'), { injector: this.injector });
  }

  // ---- shares ----

  private body(): ReturnLineInput[] {
    const rows = this.grid().rows();
    const some = (value: unknown, scale: number) => (value == null || value === '' ? null : dec(value).toString(scale));
    this.sentKeys = rows.map((r) => this.grid().keyOf(r)!);
    return rows.map((r, i) => {
      const written = this.written.get(this.sentKeys[i]);
      const amount = (name: 'goodsAmount' | 'gstAmount') => (r[name] == null || (written && written[name] === r[name]) ? null : some(r[name], 2));
      const loose = !!r['loose'];
      return {
        kind: loose ? (r['missing'] ? 'MISSING' : 'UNTAGGED') : 'TAG', tagId: loose ? null : (r['tagId'] as number), rowVersion: loose ? null : (r['rowVersion'] as number),
        billLineId: loose ? (r['billLineId'] as number) : null, pieces: Number(r['pieces'] ?? 0), grossWt: some(r['grossWt'], 3), stoneWt: loose ? some(r['stoneWt'], 3) : null,
        goodsAmount: amount('goodsAmount'), gstAmount: amount('gstAmount'), shareGoods: null, shareGst: null,
        reason: typeof r['reason'] === 'string' && r['reason'].trim() ? r['reason'].trim() : null,
      };
    });
  }

  private asked = '';
  private plan(supplierId: number | null): void {
    if (this.prompt() || this.write.locked()) return;
    const lines = this.body();
    const now = JSON.stringify([supplierId, lines]);
    if (now === this.asked) return; // only our own figures were written
    this.asked = now;
    this.previewNo++; // an answer still on its way is about the old lines
    clearTimeout(this.timer);
    if (!lines.length || supplierId === null) {
      this.preview.set(null);
      this.cellErrors.set(new Map());
      this.problems.set([]);
      return;
    }
    if (!this.checking()) this.timer = setTimeout(() => { void this.workOut(supplierId, lines); }, PREVIEW_WAIT_MS);
  }

  /** Asks for the figures and writes them into the rows. Null: no answer, or the lines have changed meanwhile. */
  private async workOut(supplierId: number, lines: ReturnLineInput[]): Promise<ReturnPreview | null> {
    const mine = ++this.previewNo;
    clearTimeout(this.timer);
    this.asked = JSON.stringify([supplierId, lines]);
    const keys = this.sentKeys;
    try {
      const preview = await this.api.previewReturn({ supplierId, lines });
      if (mine !== this.previewNo) return null;
      this.problem.set(null);
      this.preview.set(preview);
      const grid = this.grid();
      keys.forEach((key, i) => {
        const f = preview.lines[i];
        const row = grid.rows().find((r) => grid.keyOf(r) === key);
        if (!f || !row) return;
        const byHand = { goods: lines[i].goodsAmount !== null, gst: lines[i].gstAmount !== null };
        const goodsAmount = byHand.goods ? null : f.goodsAmount;
        const gstAmount = byHand.gst ? null : f.gstAmount;
        this.written.set(key, { goodsAmount, gstAmount });
        const weighed = f.grossWt !== null && f.expectedGrossWt !== null;
        const figures: Row = {
          expected: f.expectedGrossWt, difference: weighed ? dec(f.grossWt).minus(dec(f.expectedGrossWt)).toNumber() : null, shareGoods: f.shareGoods, shareGst: f.shareGst,
          ...(byHand.goods ? {} : { goodsAmount }), ...(byHand.gst ? {} : { gstAmount }),
        };
        for (const [field, value] of Object.entries(figures)) if ((row[field] ?? null) !== value) grid.setCell(key, field, value, 'system');
      });
      this.asked = JSON.stringify([supplierId, this.body()]); // what was just written is no reason to ask again
      this.mark(preview.problems.map((p) => ({ code: p.messageCode, field: p.field ?? '', text: this.text(p.messageCode, p.parameters ?? undefined), displayType: 'INLINE' as const })), keys);
      return preview;
    } catch (error) {
      if (mine === this.previewNo) this.problem.set(this.failureText(error));
      return null;
    }
  }

  /** The server's messages under their cells. Answers how many there are, the ones that name no cell too. */
  private mark(messages: readonly FieldMessage[], keys: readonly RowKey[]): number {
    const cells = new Map<string, FieldMessage>();
    const rest: string[] = [];
    const told: string[] = [];
    const rows = this.grid().rows();
    for (const m of messages) {
      if (!this.strict && m.code === 'FIELD_REQUIRED') continue; // still being filled in
      const [, at, field] = LINE_PATH.exec(m.field ?? '') ?? [];
      const key = at === undefined ? undefined : keys[Number(at)];
      if (key === undefined) rest.push(m.text);
      else {
        cells.set(cellKey(key, field && this.def.columns.some((c) => c.field === field) ? field : 'what'), m);
        const column = this.def.columns.find((c) => c.field === field) && this.def.entity.fields.find((f) => f.name === field)?.label;
        told.push([rows.find((r) => this.grid().keyOf(r) === key)?.['what'], column && this.text(column), m.text].filter(Boolean).join(' – '));
      }
    }
    this.cellErrors.set(cells);
    this.problems.set(told);
    if (rest.length) this.problem.set(rest.join(' '));
    return cells.size + rest.length;
  }

  // ---- F9, and F9 again ----

  /** First F9: everything typed is taken, the figures are read once more, and what will be written stands there in words. */
  private async ask(): Promise<void> {
    this.checking.set(true);
    try {
      const asked = await this.check();
      if (asked) this.openPrompt(asked);
    } finally {
      this.checking.set(false);
      // A share or a message that came while checking was still on: the rows may have moved.
      this.plan((this.value()['supplierId'] as number) ?? null);
    }
  }

  private async check(): Promise<SupplierReturnRequest | null> {
    this.write.error.set(null);
    this.write.inline.set([]);
    this.problem.set(null);
    this.sendText(); // a tag typed without Enter
    if (this.queue.busy() && (await this.lastScan) !== 'added') return null; // the reason stands above the box, or the queue waits for a retry
    if (this.queue.stopped()) return null;
    this.cellErrors.set(new Map());
    await new Promise<void>((drawn) => afterNextRender(() => drawn(), { injector: this.injector })); // the grid has let go of the old messages
    if (this.gone) return null;
    const [form, grid] = [this.form(), this.grid()];
    if (!(await grid.flush()) || !grid.submit()) return this.stop(() => grid.focusFirstError());
    const lines = this.body();
    if (!lines.length) {
      this.refused.set(this.text('RETURN_NO_ROWS'));
      return this.stop(() => this.focusBox());
    }
    if (!(await form.flush()) || !form.submit()) return this.stop(() => form.focusFirstError());
    const supplierId = this.value()['supplierId'] as number;
    this.strict = true;
    const preview = await this.workOut(supplierId, lines);
    if (!preview) return null;
    if (preview.problems.length) return this.stop(() => grid.focusFirstError());
    const note = this.value()['note'];
    const sum = (value: number | null) => (value === null ? null : dec(value).toString(2));
    return {
      saveKey: this.saveKey, supplierId, note: typeof note === 'string' && note.trim() ? note.trim() : null,
      lines: lines.map((l, i) => ({
        ...l, goodsAmount: sum(preview.lines[i].goodsAmount), gstAmount: sum(preview.lines[i].gstAmount), shareGoods: sum(preview.lines[i].shareGoods), shareGst: sum(preview.lines[i].shareGst),
      })),
    };
  }

  private stop(focus: () => unknown): null {
    // After `inert` has gone from the parts: a cursor can't be put into them before.
    setTimeout(() => { if (!this.gone) focus(); });
    return null;
  }

  private openPrompt(body: SupplierReturnRequest): void {
    const p = this.preview()!;
    const rows = this.grid().rows();
    const differs = p.lines.flatMap((f, i) => (f.weightDiffers ? [this.text('RETURN_ASK_WEIGHT', {
      what: rows[i]['what'], weighed: formatNumber(f.grossWt!, 3), expected: formatNumber(f.expectedGrossWt!, 3),
    })] : []));
    this.prompt.set({
      title: this.text('RETURN_ASK', { pieces: p.pieces, weight: formatNumber(p.grossWt, 3), amount: money(p.totalAmount), supplier: this.info()?.name ?? '' }),
      words: amountInWords(moneyText(p.totalAmount)),
      lines: [this.text('RETURN_ASK_AMOUNTS', { goods: money(p.goodsAmount), gst: money(p.gstAmount) }), ...(p.missingPieces ? [this.text('RETURN_ASK_MISSING', { pieces: p.missingPieces })] : [])],
      warnings: [...(dec(p.loss).isZero() ? [] : [this.text('RETURN_LOSS', { amount: money(p.loss) })]), ...differs],
    });
    // A modal scope: only a FRESH F9 saves (releaseFirst: a held key never does) and only Esc goes back. Enter does nothing.
    const unregister = this.registry.register([
      { id: 'confirmReturn', label: 'RETURN_SAVE', enabled: signal(true), shortcut: this.keys.save, releaseFirst: true, run: () => { void this.save(body); } },
      { id: 'cancelReturn', label: 'BILL_BACK', enabled: signal(true), shortcut: this.cfKeys.cancel, run: () => this.cancel() },
    ], { modal: true });
    this.closePrompt = () => {
      unregister();
      this.closePrompt = null;
      this.prompt.set(null);
    };
    afterNextRender(() => this.promptPanel()?.nativeElement.focus(), { injector: this.injector });
  }

  private cancel(): void {
    this.closePrompt?.();
    afterNextRender(() => this.grid().focusFirst(), { injector: this.injector });
  }

  /** Second F9: exactly what the panel showed. */
  private async save(body: SupplierReturnRequest): Promise<void> {
    if (!this.closePrompt) return;
    this.closePrompt();
    await this.send(body);
  }

  private async send(body: SupplierReturnRequest): Promise<void> {
    let answer: SupplierReturnAnswer | null = null;
    if (await this.write.run(body, (b) => this.api.saveReturn(b), (a) => { answer = a; })) return this.saved(answer!);
    if (this.write.lost()) return;
    // Refused: somebody else may have sold or returned a piece meanwhile. The figures as they are now, then what the server said.
    const keys = this.sentKeys;
    const said = this.write.inline().filter((m) => LINE_PATH.test(m.field ?? ''));
    await this.read(body.supplierId);
    if (!said.length) await this.workOut(body.supplierId, this.body());
    else if (this.mark(said, keys)) afterNextRender(() => this.grid().focusFirstError(), { injector: this.injector });
  }

  /** The stored return, ready to print. A key used before with other content shows what IS stored, and says so there. */
  private async saved(answer: SupplierReturnAnswer): Promise<void> {
    this.stored = true;
    const shown = await this.router.navigate(['/purchases/returns', answer.return.id], { replaceUrl: true, state: { returnDifferent: answer.different } }).catch(() => false);
    if (shown) return;
    // Its page did not load: say it is saved, or it is written a second time.
    this.stored = false;
    this.saveKey = newUuid();
    this.strict = false;
    for (const row of [...this.grid().rows()]) this.grid().deleteRow(this.grid().keyOf(row)!);
    this.written.clear();
    this.initial.set({});
    this.problem.set(this.text('RETURN_SAVED_NO', { no: answer.return.returnNo }));
  }

  // ---- moving about, leaving ----

  formDone(): void {
    this.focusBox();
  }

  private part(step: 1 | -1): void {
    const parts = ['supplier', 'scan', 'rows', 'returnable'];
    const at = parts.indexOf(this.document.activeElement?.closest('[data-cf-part]')?.getAttribute('data-cf-part') ?? 'supplier');
    for (let i = 1; i <= parts.length; i++) {
      const next = parts[(at + step * i + parts.length * i) % parts.length];
      if (next === 'supplier') return void this.form().focusFirst();
      if (next === 'scan') return this.focusBox();
      if (next === 'rows' && this.grid().rows().length) return void this.grid().focusFirst();
      if (next === 'returnable' && this.lineRows().length) return void this.lineGrid()?.focusFirst();
    }
  }

  hasUnsavedChanges(): boolean {
    return !this.stored && (this.write.locked() || this.grid().rows().length > 0 || this.queue.busy() || !!this.box()?.nativeElement.value.trim() || !!this.value()['note']);
  }

  async mayLeave(): Promise<boolean> {
    if (!this.hasUnsavedChanges()) return true;
    if (!this.write.locked()) return this.confirm.discardChanges();
    return this.confirm.ask({ title: 'RETURN_UNKNOWN_TITLE', message: 'RETURN_LEAVE_UNKNOWN', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
  }

  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedChanges()) event.preventDefault();
  }

  private failureText(error: unknown): string {
    const failure = failureOf(error);
    return serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('BILL_NO_ANSWER'));
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
