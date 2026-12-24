import { afterNextRender, Component, computed, DestroyRef, inject, Injector, signal, viewChild } from '@angular/core';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, Decimal, EntityDef, FieldMessage, formatNumber } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { istTime } from '../../../core/data/ist-time';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { CashApi, CashDirection, CashEntry, CashEntryRequest, CashKind } from '../cash-api';
import { CASH_CORRECT, CASH_CORRECT_LAYOUT, CASH_ENTRIES_GRID, CASH_ENTRY_LAYOUT, ENTRY_CHOICES, EntryChoice, entryEntity } from '../cash.defs';

type Row = Record<string, unknown>;

export const ENTRY_KEYS = { save: 'F9', add: 'Alt+A', reload: 'Alt+R' };

/** The kind and direction an offered choice stands for. OTHER goes either way. */
const CHOICE: Record<EntryChoice, { kind: CashKind; direction: CashDirection }> = {
  OPENING: { kind: 'OPENING', direction: 'IN' }, ADDED: { kind: 'ADDED', direction: 'IN' },
  EXPENSE: { kind: 'EXPENSE', direction: 'OUT' }, OTHER_IN: { kind: 'OTHER', direction: 'IN' }, OTHER_OUT: { kind: 'OTHER', direction: 'OUT' },
  BANK: { kind: 'BANK', direction: 'OUT' }, OWNER: { kind: 'OWNER', direction: 'OUT' },
};

/**
 * Cash in and out without a bill (D21): today's entries, a form to add one, and Enter on a row to correct it with its
 * opposite (the server reverses kind, direction and amount; only the reason is asked). Nothing is ever changed or deleted.
 * Opening money is offered only until the branch's first closing; bank and owner only with cash.takeOut.
 */
@Component({
  selector: 'app-cash-entries',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './cash-entries.html',
  styleUrl: './cash-entries.scss',
})
export class CashEntries {
  private readonly api = inject(CashApi);
  private readonly messages = inject(MessageService);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = ENTRY_KEYS;
  private readonly canTakeOut = inject(SessionService).can(Permission.cashTakeOut);

  readonly def = CASH_ENTRIES_GRID;
  readonly layout = CASH_ENTRY_LAYOUT;
  readonly correctEntity = CASH_CORRECT;
  readonly correctLayout = CASH_CORRECT_LAYOUT;
  private readonly openingAllowed = signal(false);
  readonly entity = computed<EntityDef>(() => entryEntity(ENTRY_CHOICES.filter((c) =>
    (c !== 'OPENING' || this.openingAllowed()) && ((c !== 'BANK' && c !== 'OWNER') || this.canTakeOut))));

  readonly entries = signal<readonly CashEntry[]>([]);
  readonly rows = computed<readonly Row[]>(() => this.entries().map((e) => this.row(e)));
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly value = signal<Row>({});
  readonly formMessages = signal<readonly FieldMessage[]>([]);
  /** The entry being corrected; null: a new entry. */
  readonly correcting = signal<CashEntry | null>(null);
  readonly correctingText = computed(() => { const e = this.correcting(); return e ? this.describe(e) : ''; });

  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['save', 'add', 'back', 'reload']));
  readonly status = computed(() => {
    const sum = this.entries().reduce((s, e) => s.plus(Decimal.from(e.direction === 'IN' ? e.amount : -e.amount)!), Decimal.ZERO);
    return [this.text('CASH_ENTRIES_NET', { amount: formatNumber(sum.toNumber(), 2) })];
  });

  private entryKey = crypto.randomUUID();
  private readonly form = viewChild<CfForm>('form');
  private request = 0;

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'save', label: 'CASH_SAVE_ENTRY', shortcut: this.keys.save, enabled: computed(() => !this.busy()), run: () => this.save() },
      { id: 'add', label: 'CASH_NEW_ENTRY', shortcut: this.keys.add, enabled: computed(() => !this.busy()), run: () => this.startNew() },
      { id: 'back', label: 'BILL_BACK', shortcut: this.cfKeys.cancel, enabled: computed(() => !this.busy() && !!this.correcting()), run: () => this.startNew() },
      { id: 'reload', label: 'CASH_RELOAD', shortcut: this.keys.reload, enabled: computed(() => !this.loading()), run: () => void this.load() },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    void this.load();
    void this.api.day(null).then((s) => this.openingAllowed.set(s.openingAllowed), () => undefined);
  }

  /** Enter or a double click on an entry: correct it, unless it is a correction, was corrected, or was taken out at a closing. */
  correct(row: Row): void {
    const entry = this.entries().find((e) => e.id === row['id']);
    if (!entry || entry.correctsId || entry.correctedById || entry.closingId) {
      this.notice.set(this.text('CASH_CANNOT_CORRECT'));
      return;
    }
    this.correcting.set(entry);
    this.entryKey = crypto.randomUUID();
    this.value.set({});
    this.formMessages.set([]);
    this.notice.set(null);
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private startNew() {
    this.correcting.set(null);
    this.entryKey = crypto.randomUUID();
    this.value.set({});
    this.formMessages.set([]);
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private async save(): Promise<void> {
    const form = this.form();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    const v = this.value();
    const note = typeof v['note'] === 'string' && v['note'].trim() ? v['note'].trim() : null;
    const fixing = this.correcting();
    let body: CashEntryRequest;
    if (fixing) body = { entryKey: this.entryKey, correctsId: fixing.id, note };
    else {
      const choice = CHOICE[v['choice'] as EntryChoice];
      body = { entryKey: this.entryKey, kind: choice.kind, direction: choice.direction, amount: Decimal.from(v['amount'])?.toString(2), note };
    }
    this.busy.set(true);
    this.error.set(null);
    this.formMessages.set([]);
    try {
      const saved = await this.api.addEntry(body);
      this.notice.set(saved.dayClosed ? this.text('CASH_ENTRY_AFTER_CLOSING') : null);
      this.startNew();
      void this.load();
    } catch (error) {
      const failure = failureOf(error);
      // No answer: the same key stays, so F9 again can never save it twice.
      if (failure.unknown) return void this.error.set(serverErrorText(failure) ?? this.text('CASH_NO_ANSWER'));
      const atField = failure.messages.filter((m) => m.displayType === 'INLINE' && m.field);
      this.formMessages.set(atField.map((m) => (m.field === 'kind' ? { ...m, field: 'choice' } : m)));
      const rest = failure.messages.filter((m) => !atField.includes(m));
      if (rest.length) this.error.set(rest.map((m) => m.text).join(' '));
      this.entryKey = crypto.randomUUID(); // refused: nothing was stored
    } finally {
      this.busy.set(false);
    }
  }

  private async load(): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const entries = await this.api.entries(null, null);
      if (mine !== this.request) return;
      this.entries.set(entries);
      this.error.set(null);
    } catch (error) {
      if (mine === this.request) {
        const failure = failureOf(error);
        this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('CASH_NO_ANSWER')));
      }
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  private row(e: CashEntry): Row {
    const marks = [
      e.correctsId ? this.text('CASH_MARK_CORRECTS', { id: e.correctsId }) : null,
      e.correctedById ? this.text('CASH_MARK_CORRECTED', { id: e.correctedById }) : null,
      e.closingId ? this.text('CASH_MARK_AT_CLOSING') : null,
      e.afterFirstCount ? this.text('CASH_MARK_AFTER_FIRST_COUNT') : null,
      e.afterClosing ? this.text('CASH_MARK_AFTER_CLOSING') : null,
    ].filter(Boolean).join(' · ');
    return {
      id: e.id, time: istTime(e.createdAt), direction: this.text(`CASH_DIR_${e.direction}`), kind: this.text(`CASH_KIND_${e.kind}`),
      amount: e.amount, note: e.note, createdBy: e.createdBy, marks,
    };
  }

  private describe(e: CashEntry): string {
    return `${this.text(`CASH_KIND_${e.kind}`)} ${e.direction === 'IN' ? '+' : '−'}${formatNumber(e.amount, 2)} · ${e.note ?? ''} · ${e.createdBy}`;
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
