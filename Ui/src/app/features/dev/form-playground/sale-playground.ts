import { JsonPipe } from '@angular/common';
import {
  afterNextRender, Component, computed, DestroyRef, effect, inject, signal, untracked, viewChild,
} from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import {
  cellKey, CF_KEYMAP, CfScreenError, CfScreenParts, CfScreenTemplate, Decimal, FieldMessage, formatNumber, RowKey,
} from '@cf/ui/core';
import { lookupPatch } from '@cf/ui/editors';
import { CfErrorItem, CfErrorSummary } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfAppShell, CfRailItem, CfStatusBar } from '@cf/ui/shell';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { FAKE_CUSTOMERS, SALE_TAGS } from './fake-party-lookup.source';
import { SALE_HEADER_ENTITY, SALE_HEADER_LAYOUT, SALE_LINES, SALE_TAG_LOOKUP, SALE_TOTAL_FIELDS } from './sale.entity';

type Row = Record<string, unknown>;
type Part = 'header' | 'lines';
/** An error as the summary shows it: the part's error plus where it is ("Line 2", "Bill"). */
type SummaryError = CfScreenError & CfErrorItem;

/** The nav rail of the demo shell (the real app builds it from the user's modules). */
const MODULES: CfRailItem[] = [
  { id: 'sales', icon: 'point_of_sale', label: 'NAV_SALES' },
  { id: 'purchase', icon: 'shopping_bag', label: 'NAV_PURCHASE' },
  { id: 'stock', icon: 'inventory_2', label: 'NAV_STOCK' },
  { id: 'karigar', icon: 'handyman', label: 'NAV_KARIGAR' },
  { id: 'ledger', icon: 'account_balance', label: 'NAV_LEDGER' },
  { id: 'reports', icon: 'bar_chart', label: 'NAV_REPORTS' },
];

/**
 * Dev sale document, laid out like docs/design-system DocumentTemplate: app shell, screen bar,
 * header panel, lines panel, totals rail, error summary and status bar. A hand-built screen TEMPLATE:
 * it owns mode, actions, totals across parts, error routing and focus between parts (docs §6a).
 */
@Component({
  selector: 'app-sale-playground',
  imports: [CfForm, CfGrid, CfAppShell, CfStatusBar, CfErrorSummary, MatIcon, JsonPipe, MsgPipe],
  templateUrl: './sale-playground.html',
  styleUrl: './sale-playground.scss',
})
export class SalePlayground implements CfScreenTemplate {
  readonly modules = MODULES;
  readonly headerDef = SALE_HEADER_ENTITY;
  readonly layout = SALE_HEADER_LAYOUT;
  readonly lineDef = SALE_LINES;
  readonly initial: Row = {
    id: 11, customerId: 2, customerName: FAKE_CUSTOMERS[1].name, customerPhone: FAKE_CUSTOMERS[1].phone,
    billDate: '2026-12-01', rate: 6500, netWt: 12, fineWt: 10.992, amount: 78000, rowVersion: 3,
  };
  readonly initialLines: Row[] = [{
    id: 71, ...lookupPatch('tagId', SALE_TAG_LOOKUP, SALE_TAGS[0]), netWt: 12, fineWt: 10.992,
    makingCharge: 0, amount: 78000, rowVersion: 1,
  }];
  readonly header = viewChild.required<CfForm>('header');
  readonly lines = viewChild.required<CfGrid>('lines');
  readonly parts = new CfScreenParts({ header: this.header, lines: this.lines });
  readonly current = signal<Part | null>(null);
  readonly ready = signal(false);
  readonly values = signal<Row>(this.initial);
  readonly context = computed(() => ({ rate: this.values()['rate'] }));
  readonly payload = signal<unknown>(null);
  private readonly messages = inject(MessageService);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = inject(CF_KEYMAP);
  readonly actions = ['save', 'nextPart', 'prevPart', 'focusHeader', 'focusLines', 'simulateErrors'];
  readonly screenErrors = signal<readonly FieldMessage[]>([]);
  /** The error summary shows only after a save attempt (or a simulated server answer). */
  private readonly attempted = signal(false);
  private readonly rejected = signal(new Map<string, { value: unknown; text: string }>());
  readonly serverErrors = computed(() => {
    const result = new Map<string, string>();
    if (!this.rejected().size) return result;
    for (const row of this.lines().rows()) {
      for (const field of ['grossWt', 'makingCharge']) {
        const id = cellKey(this.lines().keyOf(row), field);
        const error = this.rejected().get(id);
        if (error && Object.is(row[field], error.value)) result.set(id, error.text);
      }
    }
    return result;
  });

  /** Header totals = the sum of the ROUNDED line values (round each line first, then sum: never the reverse). */
  private readonly sums = computed(() => {
    const rows = this.lines().rows();
    return Object.fromEntries(SALE_TOTAL_FIELDS.map((field) => {
      const sum = rows.reduce((acc, row) => acc.plus(Decimal.from(row[field]) ?? Decimal.ZERO), Decimal.ZERO);
      return [field, sum.toNumber()];
    }));
  });

  // ------------------------------------------------------------ what the rail, summary and status bar show

  /** Totals rail figures, formatted en-IN with fixed decimals (weights 3, money 2). */
  readonly totals = computed(() => {
    const v = this.values();
    const making = this.ready()
      ? this.lines().rows().reduce((acc, row) => acc.plus(Decimal.from(row['makingCharge']) ?? Decimal.ZERO), Decimal.ZERO)
      : Decimal.ZERO;
    return {
      netWt: formatNumber(v['netWt'] ?? 0, 3),
      fineWt: formatNumber(v['fineWt'] ?? 0, 3),
      making: formatNumber(making.toNumber(), 2),
      amount: formatNumber(v['amount'] ?? 0, 2),
      lines: this.ready() ? this.lines().rows().length : 0,
    };
  });
  readonly rateText = computed(() => formatNumber(this.values()['rate'] ?? 0, 2));

  readonly summaryErrors = computed<readonly SummaryError[]>(() => {
    if (!this.attempted() || !this.ready()) return [];
    const rows = this.lines().rows();
    return this.parts.errors().map((e) => ({ ...e, context: this.where(e.rowKey, rows) }));
  });
  readonly summaryMessages = computed(() => this.screenErrors().map((m) => m.text));

  /** Keys for the part that has focus, built from the action registry (so every key shown works). */
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), this.current() === 'lines'
    ? ['save', 'prevPart', 'focusHeader', 'nextPart']
    : ['save', 'nextPart', 'focusLines', 'prevPart']));
  readonly statusText = computed(() => {
    if (!this.ready()) return [];
    if (this.payload() && !this.parts.dirty()) return [this.messages.resolve('SALE_STATUS_LOGGED').text];
    return this.parts.dirty() ? [this.messages.resolve('SALE_STATUS_UNSAVED').text] : [];
  });

  constructor() {
    const enabled = this.ready.asReadonly();
    this.registry.register([
      { id: 'save', label: 'ACTION_SAVE', enabled, shortcut: this.keys.save, run: () => this.save() },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', enabled, shortcut: this.keys.nextPart,
        run: () => { this.parts.focusNext(this.current()); } },
      { id: 'prevPart', label: 'ACTION_PREV_PART', enabled, shortcut: this.keys.prevPart,
        run: () => { this.parts.focusPrev(this.current()); } },
      { id: 'focusHeader', label: 'SALE_HEADER', enabled, shortcut: this.keys.parts[0],
        run: () => { this.parts.focusPart(0); } },
      { id: 'focusLines', label: 'SALE_LINES', enabled, shortcut: this.keys.parts[1],
        run: () => { this.parts.focusPart(1); } },
      { id: 'simulateErrors', label: 'DEV_SIMULATE_SERVER_ERRORS', enabled, run: () => this.simulate() },
    ], { destroyRef: inject(DestroyRef) });

    // Wait for the grid's initial load, then stage one update and two additions for the error demo.
    afterNextRender(() => {
      this.lines().setCell(71, 'makingCharge', 50);
      for (const tag of SALE_TAGS.slice(1, 3)) this.lines().addRow(lookupPatch('tagId', SALE_TAG_LOOKUP, tag), 'lookup');
      this.ready.set(true);
    });
    effect(() => {
      if (!this.ready()) return;
      const patch = this.sums();
      // A derived header write must not make the effect depend on the header it updates.
      untracked(() => this.header().set(patch, 'system'));
    });
  }

  describe() { return { parts: this.parts.describe(), actions: this.actions }; }

  /** The summary's jump: the template knows the parts, so it moves focus. */
  jump(error: SummaryError) {
    if (error.rowKey !== undefined) this.lines().focusCell(error.rowKey, error.field);
    else this.header().focusField(error.field);
  }

  /** "Line 2" for a grid error (its position among the lines), "Bill" for a header error. */
  private where(rowKey: RowKey | undefined, rows: readonly Row[]): string {
    if (rowKey === undefined) return this.messages.resolve('SALE_HEADER').text;
    const index = rows.findIndex((row) => this.lines().keyOf(row) === rowKey);
    return this.messages.resolve('SALE_LINE_NO', { n: index >= 0 ? index + 1 : rows.length + 1 }).text;
  }

  private save() {
    this.attempted.set(true);
    if (!this.parts.submitAll()) {
      this.parts.focusFirstInvalid();
      return;
    }
    // Ctrl+S may just have promoted the trailing row, before the totals effect has run.
    this.header().set(this.sums(), 'system');
    const payload = this.parts.saveObj();
    this.payload.set(payload);
    console.info('[sale-playground] save', payload);
  }

  private simulate() {
    const inline = (field: string, code: string): FieldMessage => ({
      field, code, displayType: 'INLINE', text: this.messages.resolve(code).text,
    });
    const routed = this.parts.routeMessages([
      inline('lines.add[1].grossWt', 'SALE_GROSS_ERROR'),
      inline('lines.update[0].makingCharge', 'SALE_MAKING_ERROR'),
    ]);
    const rejected = new Map<string, { value: unknown; text: string }>();
    for (const row of this.lines().rows()) {
      for (const field of ['grossWt', 'makingCharge']) {
        const id = cellKey(this.lines().keyOf(row), field);
        const message = routed.parts['lines'].find(m => m.field === id);
        if (message) rejected.set(id, { value: row[field], text: message.text });
      }
    }
    this.rejected.set(rejected);
    this.screenErrors.set(routed.screen);
    this.attempted.set(true);
  }
}
