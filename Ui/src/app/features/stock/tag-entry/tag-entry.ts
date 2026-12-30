import { Location } from '@angular/common';
import {
  afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, input, signal, untracked, viewChild,
} from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import {
  CF_KEYMAP, CfScreenError, CfScreenParts, CfScreenTemplate, FieldMessage, formatNumber, Mode, RowKey, toDateOnly,
} from '@cf/ui/core';
import { CfBanner, CfErrorItem, CfErrorSummary } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { capEntityAccess, CfDirtyAware } from '@cf/ui/templates';
import { firstValueFrom } from 'rxjs';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { apiResponseOf } from '../../../core/data/api-error';
import { newUuid } from '../../../core/data/uuid';
import { ApiMessage } from '../../../core/models/api.model';
import { ApiService } from '../../../core/services/api.service';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { istTime } from '../../../core/data/ist-time';
import { PurchaseApi, PurchaseLineForTag } from '../../purchases/purchase-api';
import { LabelApi, LabelCopy } from '../label/label-api';
import { LabelPrinting } from '../label/label-printing';
import {
  HUID_GRID, KEEP_ON_NEXT, STONE_GRID, TAG_ENTITY, TAG_LAYOUT, TAG_MOVE_ENTITY, TAG_MOVE_LAYOUT,
} from './tag-entry.entity';
import { lineAmount, lineGrams, stoneWeight } from './tag-weights';

type Row = Record<string, unknown>;
type Part = 'header' | 'stones' | 'huids';
type SummaryError = CfScreenError & CfErrorItem;
type ServerErrors = ReadonlyMap<string, FieldMessage>;

/** One stock movement of the tag (C# StockMovementDto), oldest first. */
interface MovementDto {
  id: number;
  movementType: string;
  fromBranchName: string | null;
  toBranchName: string | null;
  grossWt: number;
  netWt: number;
  fineWt: number;
  reason: string | null;
  /** The bill's number, or the return's to the supplier. */
  refDocNo: string | null;
  createdBy: string | null;
}

/** GET api/stock/tags/{id} (C# TagDto). `costAmount` is absent for users without stock.viewCost. */
interface TagDto extends Row {
  id: number;
  tagNo: string;
  status: 'IN_STOCK' | 'SOLD' | 'REMOVED' | 'SENT_BACK';
  rowVersion: number;
  stones: Row[];
  huids: Row[];
  movements: MovementDto[];
  /** Labels printed for it, newest first; absent without stock.countView (D26). */
  labels?: LabelCopy[];
  /** Something that stands on the last label is different now. */
  labelOutdated?: boolean;
  /** The purchase bill it was tagged from (D27); absent without the right to see costs. */
  purchaseLineId?: number;
  purchaseBillId?: number;
  purchaseBillNo?: string;
}

/** The piece Ctrl+P prints: the stored one on the screen, else the one saved last (Save and next). */
interface LabelTarget { id: number; tagNo: string; copies: readonly LabelCopy[]; inStock: boolean; onScreen: boolean }

export const LABEL_KEY = 'Ctrl+P';

interface TagSaveResponse {
  tag: TagDto;
  /** Message codes of non-blocking warnings (HUID_MISSING). */
  warnings: string[];
}

/** The header fields the API takes (TagHeaderInput). Display-only fields (names, tagNo, status) stay home. */
const HEADER_INPUT = [
  'id', 'rowVersion', 'categoryId', 'purityId', 'grossWt', 'stoneWt', 'netWt', 'fineWt', 'makingType',
  'makingValue', 'supplierId', 'costAmount', 'receivedOn', 'remarks',
] as const;

/**
 * Tag entry: one physical piece. A hand-built screen TEMPLATE (docs §6a): it loads, owns mode + initial, saves the
 * header and both grids as ONE payload (`parts.saveObj()`), routes server messages to each part and moves focus.
 *
 * Weights: the screen keeps a live preview (stone grams per line, stone total, net, fine), rounded at the same
 * places as the server (tag-weights.ts). The server recomputes and refuses any different value.
 */
@Component({
  selector: 'app-tag-entry',
  imports: [CfForm, CfGrid, CfErrorSummary, CfBanner, MatIcon, MsgPipe],
  templateUrl: './tag-entry.html',
  styleUrl: './tag-entry.scss',
})
export class TagEntry implements CfScreenTemplate, CfDirtyAware {
  /** Route parameter (`stock/tag/:id`), bound by withComponentInputBinding(). Absent on `stock/tag/new`. */
  readonly id = input<string>();
  /** `stock/tag/new?line=12`: the next piece of this purchase line (D27). */
  readonly line = input<string>();

  private readonly api = inject(ApiService);
  private readonly session = inject(SessionService);
  private readonly messages = inject(MessageService);
  private readonly purchases = inject(PurchaseApi);
  private readonly labelApi = inject(LabelApi);
  private readonly labels = inject(LabelPrinting);
  private readonly location = inject(Location);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);

  readonly canEdit = this.session.can(Permission.stockEdit);
  readonly canMove = this.session.can(Permission.stockMove);
  /** Cost is capped hidden (the field-state engine hides it) for users the API never sends it to. */
  private readonly costCap: Record<string, 'hidden'> = this.session.can(Permission.stockViewCost) ? {} : { costAmount: 'hidden' };
  /** The purchase line the new piece belongs to, with what is left on it. */
  readonly billLine = signal<PurchaseLineForTag | null>(null);
  /** From a bill, stored or new: category, purity, supplier and cost are the bill's (the server refuses or replaces others). */
  private readonly fromBill = computed(() => !!this.billLine() || !!this.tag()?.purchaseLineId);
  readonly entity = computed(() => capEntityAccess(TAG_ENTITY,
    this.fromBill() ? { categoryId: 'read', purityId: 'read', supplierId: 'read', costAmount: 'read', ...this.costCap } : this.costCap, false));
  readonly fromBillText = computed(() => {
    const l = this.billLine();
    return l && this.messages.resolve('TAG_FROM_BILL', { no: l.billNo, line: l.lineNo, supplier: l.supplierName, left: l.piecesLeft, weight: formatNumber(l.netWtLeft, 3) }).text;
  });
  readonly billOf = computed(() => {
    const [l, t] = [this.billLine(), this.tag()];
    return l ? { id: l.billId, no: l.billNo } : t?.purchaseBillNo ? { id: t.purchaseBillId ?? null, no: t.purchaseBillNo } : null;
  });
  readonly layout = TAG_LAYOUT;
  readonly stoneDef = STONE_GRID;
  readonly huidDef = HUID_GRID;
  readonly moveEntity = TAG_MOVE_ENTITY;
  readonly moveLayout = TAG_MOVE_LAYOUT;

  readonly header = viewChild.required<CfForm>('header');
  readonly stones = viewChild.required<CfGrid>('stones');
  readonly huids = viewChild.required<CfGrid>('huids');
  /**
   * A new piece's save key: the same on every try of its save, so a repeat after a lost answer gets the piece already
   * stored, never a second one (server: migration 121). Null for a stored tag.
   */
  private saveKey: string | null = null;

  readonly parts = new CfScreenParts({ header: this.header, stones: this.stones, huids: this.huids });

  // mode and initial (and the grids' rows) always change TOGETHER, in load().
  readonly mode = signal<Mode>('Add');
  readonly initial = signal<Row>({});
  readonly stoneRows = signal<readonly Row[]>([]);
  readonly huidRows = signal<readonly Row[]>([]);
  readonly values = signal<Row>({});
  /** The stored tag (Edit / Detail), null for a new one. */
  readonly tag = signal<TagDto | null>(null);
  readonly ready = signal(false);
  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly current = signal<Part | null>(null);
  /** "RG00042 saved": stays visible after Save and next, so the counter can write the number on the label. */
  readonly lastSaved = signal<string | null>(null);
  readonly warnings = signal<readonly string[]>([]);

  readonly labelKey = LABEL_KEY;
  /** The piece saved last, kept while the next one is typed: its label is still to be printed. */
  private readonly savedPiece = signal<TagDto | null>(null);
  readonly labelTarget = computed<LabelTarget | null>(() => {
    const [shown, tag] = [this.tag(), this.tag() ?? this.savedPiece()];
    return tag && { id: tag.id, tagNo: tag.tagNo, copies: tag.labels ?? [], inStock: tag.status === 'IN_STOCK', onScreen: !!shown };
  });
  readonly printingLabel = signal(false);
  /** Why no label came, or that a second one was asked for. */
  readonly labelNotice = signal<{ kind: 'info' | 'error'; text: string } | null>(null);
  /** The question "printed before, one more?" was shown for this piece and this many labels. */
  private labelAsked: { id: number; copies: number } | null = null;
  readonly labelCopies = computed(() => (this.tag()?.labels ?? []).map((c) => ({ ...c, at: istTime(c.printedAt) })));
  readonly labelOutdated = computed(() => this.tag()?.status === 'IN_STOCK' && !!this.tag()?.labelOutdated);

  readonly headerMessages = signal<readonly FieldMessage[]>([]);
  readonly stoneErrors = signal<ServerErrors>(new Map());
  readonly huidErrors = signal<ServerErrors>(new Map());
  readonly screenErrors = signal<readonly FieldMessage[]>([]);
  private readonly attempted = signal(false);

  readonly moveValue = signal<Row>({});
  /** A Remove reason to start from, e.g. "Missing at stock count 12 (24/12/2026)" (D20). The person still presses Remove. */
  readonly moveInitial = signal<Row>({});
  readonly moveMessages = signal<readonly FieldMessage[]>([]);
  readonly moving = signal(false);
  readonly showMove = computed(() => this.canMove && this.tag()?.status === 'IN_STOCK');
  readonly movements = computed(() => (this.tag()?.movements ?? []).map((m) => ({
    ...m,
    grossText: formatNumber(m.grossWt, 3),
    netText: formatNumber(m.netWt, 3),
    fineText: formatNumber(m.fineWt, 3),
  })));

  readonly editable = computed(() => this.mode() !== 'Detail');
  readonly gridMode = computed<Mode>(() => (this.editable() ? 'Edit' : 'Detail'));
  readonly actions = ['save', 'saveAndNext', 'newTag', 'nextPart', 'prevPart', 'toList'];

  readonly summaryErrors = computed<readonly SummaryError[]>(() => {
    if (!this.attempted() || !this.ready()) return [];
    return this.parts.errors().map((e) => ({ ...e, context: this.where(e) }));
  });
  readonly summaryMessages = computed(() => this.screenErrors().map((m) => m.text));
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['save', 'saveAndNext', 'nextPart', 'newTag']));

  constructor() {
    // Only for who may print a label: for everyone else Ctrl+P stays the browser's own.
    if (this.canEdit) {
      this.registry.register([
        // releaseFirst: the second Ctrl+P that prints one more label must be a press of its own, not a held key.
        { id: 'printLabel', label: 'LABEL_PRINT', shortcut: LABEL_KEY, releaseFirst: true,
          enabled: computed(() => !this.saving() && !this.loading() && !this.printingLabel()), run: () => this.printLabel() },
      ], { destroyRef: inject(DestroyRef) });
    }
    inject(DestroyRef).onDestroy(() => (this.gone = true));
    const canSave = computed(() => this.ready() && this.editable() && !this.saving());
    this.registry.register([
      { id: 'save', label: 'ACTION_SAVE', enabled: canSave, shortcut: this.keys.save, run: () => this.save(false) },
      {
        id: 'saveAndNext', label: 'TAG_SAVE_NEXT', enabled: computed(() => canSave() && this.mode() === 'Add'),
        shortcut: this.keys.saveAndNew, run: () => this.save(true),
      },
      {
        id: 'newTag', label: 'TAG_NEW', enabled: computed(() => this.canEdit && !this.saving()),
        shortcut: this.keys.newRecord, run: () => { void this.router.navigate(['/stock/tag/new']); },
      },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', enabled: this.ready, shortcut: this.keys.nextPart,
        run: () => { this.parts.focusNext(this.current()); } },
      { id: 'prevPart', label: 'ACTION_PREV_PART', enabled: this.ready, shortcut: this.keys.prevPart,
        run: () => { this.parts.focusPrev(this.current()); } },
      { id: 'toList', label: 'STOCK_TITLE', enabled: this.ready, run: () => { void this.router.navigate(['/stock']); } },
    ], { destroyRef: inject(DestroyRef) });

    afterNextRender(() => this.ready.set(true));

    // Load whenever the route id changes (a new tag, or another tag opened from the list).
    effect(() => {
      const id = this.id();
      const line = Number(this.line());
      untracked(() => {
        this.billLine.set(null);
        if (id) {
          void this.open(Number(id));
          return;
        }
        if (line) {
          void this.openLine(line, {});
          return;
        }
        this.startNew({});
        // The cursor starts in the header's first field. The form keeps this wish until its lazy editors have loaded.
        afterNextRender(() => this.header().focusFirst(), { injector: this.injector });
      });
    });

    // Stone lines: grams per line (carats × 0.2, rounded per line) and, with a rate, the amount; then the
    // header's stone weight = the sum of the ROUNDED lines. The formula language has no unit branch, so the
    // screen writes them, as 'system' (calculated), through the same write path as everything else.
    effect(() => {
      if (!this.ready()) return;
      const grid = this.stones();
      const rows = grid.rows();
      untracked(() => {
        if (!this.editable()) return;
        for (const row of rows) {
          const key = grid.keyOf(row);
          if (key === undefined) continue;
          const grams = lineGrams(row['weight'], row['weightUnit']);
          if ((row['weightG'] ?? null) !== grams) grid.setCell(key, 'weightG', grams, 'system');
          const amount = lineAmount(row['weight'], row['rate']);
          if (amount !== null && row['amount'] !== amount) grid.setCell(key, 'amount', amount, 'system');
        }
        const stoneWt = stoneWeight(grid.rows());
        if (this.header().value()['stoneWt'] !== stoneWt) this.header().set({ stoneWt }, 'system');
      });
    });
  }

  describe() { return { mode: this.mode(), tagNo: this.tag()?.tagNo ?? null, parts: this.parts.describe(), actions: this.actions }; }

  hasUnsavedChanges(): boolean {
    return this.editable() && this.parts.dirty();
  }

  jump(error: SummaryError) {
    const part = error.part as Part;
    if (part === 'header') this.header().focusField(error.field);
    else if (error.rowKey !== undefined) this[part]().focusCell(error.rowKey, error.field);
  }

  // ------------------------------------------------------------------------------------------------ load

  private async open(id: number) {
    this.loading.set(true);
    try {
      const res = await firstValueFrom(this.api.get<TagDto>(`stock/tags/${id}`));
      if (res.data) this.show(res.data);
    } catch (error) {
      // Usually on the screen already as a toast or dialog (TAG_NOT_FOUND, offline).
      if (!this.messages.wasShown(error)) this.screenErrors.set(apiResponseOf(error)?.messages ?? []);
    } finally {
      this.loading.set(false);
    }
  }

  /** A new piece of a purchase line: its own fields come from the bill, making from the category (or the piece before). */
  private async openLine(lineId: number, keep: Row) {
    this.loading.set(true);
    try {
      const l = await this.purchases.line(lineId);
      if (l.piecesLeft <= 0) return void this.router.navigate(['/purchases', l.billId]); // nothing left: back to the bill
      this.billLine.set(l);
      this.startNew({
        makingType: l.defaultMakingType, makingValue: l.defaultMakingValue, ...keep,
        categoryId: l.categoryId, categoryName: l.categoryName, metalType: l.metalType, purityId: l.purityId, purityCode: l.purityCode,
        touchPercent: l.touchPercent, supplierId: l.supplierId, supplierName: l.supplierName,
      });
      afterNextRender(() => this.header().focusField('grossWt'), { injector: this.injector });
    } catch (error) {
      this.billLine.set(null);
      this.mode.set('Detail'); // never a piece without its bill by accident
      const told = apiResponseOf(error)?.messages ?? [];
      this.screenErrors.set(told.length ? told : [this.inline('id', 'TAG_BILL_NOT_LOADED')]);
    } finally {
      this.loading.set(false);
    }
  }

  openBill(id: number) {
    void this.router.navigate(['/purchases', id]);
  }

  /** Show a stored tag: Edit while it is in stock and the user may edit, else read-only. */
  private show(tag: TagDto) {
    this.billLine.set(null);
    this.tag.set(tag);
    this.saveKey = null; // a stored tag: its key stays with it on the server
    this.labelNotice.set(null);
    this.labelAsked = null;
    this.clearMessages();
    this.mode.set(tag.status === 'IN_STOCK' && this.canEdit ? 'Edit' : 'Detail');
    // The header form gets the tag's own fields; the lists go to the grids (and the movement table).
    this.initial.set(Object.fromEntries(Object.entries(tag).filter(([k]) => !Array.isArray(tag[k]))));
    this.stoneRows.set(tag.stones);
    this.huidRows.set(tag.huids);
    this.moveValue.set({});
    const reason = (this.location.getState() as { removeReason?: unknown } | null)?.removeReason;
    this.moveInitial.set(typeof reason === 'string' ? { reason } : {});
  }

  /** A blank tag, prefilled with `keep` (Save and next keeps category, purity, making, supplier, date). */
  private startNew(keep: Row) {
    this.tag.set(null);
    this.saveKey = newUuid(); // a new piece, a new key (also after "Save and next")
    this.clearMessages();
    this.mode.set(this.canEdit ? 'Add' : 'Detail');
    this.initial.set({ receivedOn: toDateOnly(new Date()), ...keep });
    this.stoneRows.set([]);
    this.huidRows.set([]);
  }

  private clearMessages() {
    this.attempted.set(false);
    this.headerMessages.set([]);
    this.stoneErrors.set(new Map());
    this.huidErrors.set(new Map());
    this.screenErrors.set([]);
    this.moveMessages.set([]);
  }

  // ------------------------------------------------------------------------------------------------ save

  private async save(next: boolean) {
    this.attempted.set(true);
    this.warnings.set([]);
    // Typed lookup text (category, purity, supplier, a stone type in an open cell) is resolved first.
    if (!(await this.parts.flushAll())) return;
    if (!this.parts.submitAll()) {
      this.parts.focusFirstInvalid();
      return;
    }
    const all = this.parts.saveObj();
    const value = all.header as Row;
    const body = {
      header: { ...Object.fromEntries(HEADER_INPUT.map((f) => [f, value[f] ?? null])), saveKey: this.mode() === 'Add' ? this.saveKey : null, purchaseLineId: this.billLine()?.lineId ?? null },
      stones: all.stones,
      huids: all.huids,
    };
    this.saving.set(true);
    try {
      const res = await firstValueFrom(this.api.post<TagSaveResponse>('stock/tags/save', body));
      const saved = res.data!;
      this.lastSaved.set(saved.tag.tagNo);
      this.savedPiece.set(saved.tag);
      this.labelNotice.set(null);
      this.labelAsked = null;
      this.warnings.set(saved.warnings.map((code) => this.messages.resolve(code, { tagNo: saved.tag.tagNo }).text));
      const line = this.billLine()?.lineId;
      if (next && line) {
        await this.openLine(line, Object.fromEntries(['makingType', 'makingValue', 'receivedOn'].map((f) => [f, value[f] ?? null])));
      } else if (next) {
        this.location.replaceState('/stock/tag/new');
        this.startNew(Object.fromEntries(KEEP_ON_NEXT.map((f) => [f, value[f] ?? null])));
        // Next piece on the same tray: straight to the gross weight.
        afterNextRender(() => this.header().focusField('grossWt'), { injector: this.injector });
      } else {
        // replaceState: the URL now names the saved tag without re-creating the screen (a reload opens it again).
        this.location.replaceState(`/stock/tag/${saved.tag.id}`);
        this.show(saved.tag);
      }
    } catch (error) {
      const response = apiResponseOf(error);
      if (!response) throw error;
      this.route(response.messages);
    } finally {
      this.saving.set(false);
    }
  }

  /** Server messages to their part: `header.grossWt`, `stones.add[1].weight`, `huids.add[0].huid`. */
  private route(messages: readonly ApiMessage[]) {
    const routed = this.parts.routeMessages(messages);
    const byCell = (list: readonly FieldMessage[]) => new Map(list.map((m) => [m.field!, m]));
    this.headerMessages.set(routed.parts['header']);
    this.stoneErrors.set(byCell(routed.parts['stones']));
    this.huidErrors.set(byCell(routed.parts['huids']));
    // Toasts and dialogs were already shown by the interceptor; the summary lists what has no field.
    this.screenErrors.set(routed.screen.filter((m) => m.displayType === 'INLINE'));
    this.parts.focusFirstInvalid();
  }

  // ------------------------------------------------------------------------------------------------ label

  private gone = false;

  /**
   * Prints the label of the piece the button names. A first label prints at once; for a piece that has one, this says so and
   * the next Ctrl+P prints. The cursor is never moved: after Save and next somebody may be typing the next piece.
   */
  private async printLabel() {
    const target = this.labelTarget();
    this.labelNotice.set(null);
    if (!target) return this.labelSays('LABEL_NO_PIECE');
    if (!target.inStock) return this.labelSays('LABEL_ONLY_IN_STOCK', { tagNo: target.tagNo });
    // Only for the piece on the screen: the one saved last is stored as it is, whatever is being typed now.
    if (target.onScreen && this.hasUnsavedChanges()) return this.labelSays('LABEL_SAVE_FIRST');
    const copies = target.copies.length;
    if (copies && !(this.labelAsked?.id === target.id && this.labelAsked.copies === copies)) return this.askAgain(target);

    this.printingLabel.set(true);
    try {
      const result = await this.labels.print([{ tagId: target.id, printedBefore: copies }], () => !this.gone);
      if (result.kind === 'printed') {
        const { labels, printedAt, printedBy } = result.answer;
        this.setCopies(target.id, [{ copyNo: labels[0].copyNo, printedAt, printedBy }, ...target.copies], true);
        this.labelAsked = null;
      } else if (result.kind === 'meanwhile') {
        // Another person, or our own print whose answer was lost: show the real number, then ask.
        const now = await this.labelApi.copies(target.id);
        this.setCopies(target.id, now, false);
        if (this.labelTarget()?.id === target.id) this.askAgain(this.labelTarget()!);
      } else {
        this.labelNotice.set({ kind: 'error', text: result.text });
      }
    } catch (error) {
      this.labelNotice.set({ kind: 'error', text: this.labels.failureText(error, 'LABEL_NO_ANSWER') });
    } finally {
      this.printingLabel.set(false);
    }
  }

  private askAgain(target: LabelTarget) {
    this.labelAsked = { id: target.id, copies: target.copies.length };
    const last = target.copies[0];
    this.labelSays('LABEL_ASK_AGAIN', { tagNo: target.tagNo, n: target.copies.length, at: istTime(last.printedAt), by: last.printedBy, key: LABEL_KEY });
  }

  private labelSays(code: string, params?: Record<string, unknown>) {
    this.labelNotice.set({ kind: 'info', text: this.messages.resolve(code, params).text });
  }

  /** The same piece may be on the screen and the one saved last. The form is not touched. */
  private setCopies(id: number, labels: LabelCopy[], fresh: boolean) {
    const update = (tag: TagDto | null) => (tag?.id === id ? { ...tag, labels, ...(fresh ? { labelOutdated: false } : {}) } : tag);
    this.tag.update(update);
    this.savedPiece.update(update);
  }

  // ------------------------------------------------------------------------------------------------ remove / transfer

  async remove() {
    const tag = this.tag();
    const reason = String(this.moveValue()['reason'] ?? '').trim();
    if (!tag) return;
    if (!reason) {
      this.moveMessages.set([this.inline('reason', 'REMOVE_REASON_REQUIRED')]);
      return;
    }
    await this.move(`stock/tags/${tag.id}/remove`, { rowVersion: tag.rowVersion, reason });
  }

  async transfer() {
    const tag = this.tag();
    const toBranchId = this.moveValue()['toBranchId'];
    if (!tag) return;
    if (toBranchId == null) {
      this.moveMessages.set([this.inline('toBranchId', 'TRANSFER_BRANCH_INVALID')]);
      return;
    }
    await this.move(`stock/tags/${tag.id}/transfer`, { rowVersion: tag.rowVersion, toBranchId });
  }

  private async move(endpoint: string, body: Row) {
    this.moving.set(true);
    this.moveMessages.set([]);
    try {
      await firstValueFrom(this.api.post<unknown>(endpoint, body));
      // Reload: the status, branch and movement list all changed. A transferred tag is no longer ours to open.
      const tag = this.tag()!;
      if ('toBranchId' in body) void this.router.navigate(['/stock']);
      else await this.open(tag.id);
    } catch (error) {
      const response = apiResponseOf(error);
      if (!response) throw error;
      this.moveMessages.set(response.messages.filter((m) => m.displayType === 'INLINE'));
    } finally {
      this.moving.set(false);
    }
  }

  private inline(field: string, code: string): FieldMessage {
    return { field, code, displayType: 'INLINE', text: this.messages.resolve(code).text };
  }

  /** "Stone 2" / "HUID 1" / "Tag" for the error summary. */
  private where(error: SummaryError): string {
    if (error.part === 'header' || error.rowKey === undefined) return this.messages.resolve('TAG_TITLE').text;
    const grid = this[error.part as 'stones' | 'huids']();
    const rows = grid.rows();
    const index = rows.findIndex((row) => grid.keyOf(row) === (error.rowKey as RowKey));
    const n = index >= 0 ? index + 1 : rows.length + 1;
    return this.messages.resolve(error.part === 'stones' ? 'TAG_STONE_NO' : 'TAG_HUID_NO', { n }).text;
  }
}
