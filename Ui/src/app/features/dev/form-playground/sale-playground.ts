import { JsonPipe } from '@angular/common';
import {
  afterNextRender, Component, computed, DestroyRef, effect, inject, signal, untracked, viewChild,
} from '@angular/core';
import { MatButton } from '@angular/material/button';
import { ScreenActionRegistry } from '@cf/ui/actions';
import {
  cellKey, CF_KEYMAP, CfScreenParts, CfScreenTemplate, Decimal, EntityDef, FieldMessage, FormLayout, GridDef,
} from '@cf/ui/core';
import { lookupPatch } from '@cf/ui/editors';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { FAKE_PARTIES, SALE_TAGS } from './fake-party-lookup.source';
import { TAG_DETAILS_ENTITY, TAG_HEADER_ENTITY } from './tag.entity';

type Row = Record<string, unknown>;
const tagLookup = {
  id: 'item.tag', valueField: 'id', displayField: 'tagNo', codeField: 'tagNo', textField: 'tagNo',
  map: { grossWt: 'grossWt', stoneWt: 'stoneWt', purity: 'purity' },
};
const totals = ['netWt', 'fineWt', 'amount'];
const header: EntityDef = {
  name: 'sale', rowKey: 'id',
  fields: [
    ...TAG_HEADER_ENTITY.fields.filter(f => ['id', 'partyId', 'partyName', 'tagDate', 'partyPhone', 'stateCode'].includes(f.name)),
    { name: 'rate', type: 'number', scale: 2, label: 'SALE_RATE', required: true, min: 0 },
    { name: 'netWt', type: 'number', scale: 3, access: 'read', label: 'TAG_NET_WT' },
    { name: 'fineWt', type: 'number', scale: 3, access: 'read', label: 'TAG_FINE_WT' },
    { name: 'amount', type: 'number', scale: 2, access: 'read', label: 'SALE_AMOUNT' },
  ],
};
const lines: GridDef = {
  entity: {
    name: 'SALE_LINES', rowKey: 'id', rowVersion: 'updatedAt',
    fields: [
      { name: 'id', type: 'number', key: 'auto', label: 'TAG_ID' },
      { name: 'tagId', type: 'lookup', storage: 'number', label: 'TAG_NO', required: true, lookup: tagLookup },
      { name: 'tagNo', type: 'text', access: 'hidden', label: 'TAG_NO' },
      ...TAG_DETAILS_ENTITY.fields.filter(f => ['grossWt', 'stoneWt', 'netWt', 'purity', 'fineWt'].includes(f.name)),
      { name: 'makingCharge', type: 'number', scale: 2, min: 0, label: 'SALE_MAKING', defaults: { add: 0 } },
      { name: 'amount', type: 'number', scale: 2, label: 'SALE_AMOUNT', access: 'read',
        formula: 'netWt * ctx_rate + makingCharge' },
    ],
  },
  editable: true, paging: false, showRowNumbers: true,
  columns: [
    { field: 'tagId', editable: true, frozen: 'start' },
    { field: 'grossWt', editable: true }, { field: 'stoneWt', editable: true }, { field: 'netWt' },
    { field: 'purity', editable: true }, { field: 'fineWt' },
    { field: 'makingCharge', editable: true }, { field: 'amount' },
  ],
};

@Component({
  selector: 'app-sale-playground',
  imports: [CfForm, CfGrid, MatButton, JsonPipe, MsgPipe],
  templateUrl: './sale-playground.html',
  styleUrl: './sale-playground.scss',
})
export class SalePlayground implements CfScreenTemplate {
  readonly headerDef = header;
  readonly layout: FormLayout = { sections: [{ columns: 3, fields: ['partyId', 'tagDate', 'rate', ...totals] }] };
  readonly lineDef = lines;
  readonly initial = { id: 11, partyId: 2, partyName: FAKE_PARTIES[1].name, tagDate: '2026-12-01', rate: 6500 };
  readonly initialLines: Row[] = [{
    id: 71, ...lookupPatch('tagId', tagLookup, SALE_TAGS[0]), netWt: 12, fineWt: 10.992,
    makingCharge: 0, amount: 78000, updatedAt: '2026-12-01T06:30:12.123456+00:00',
  }];
  readonly header = viewChild.required<CfForm>('header');
  readonly lines = viewChild.required<CfGrid>('lines');
  readonly parts = new CfScreenParts({ header: this.header, lines: this.lines });
  readonly current = signal<'header' | 'lines' | null>(null);
  readonly ready = signal(false);
  readonly values = signal<Row>(this.initial);
  private readonly rate = computed(() => this.values()['rate']);
  readonly context = computed(() => ({ rate: this.rate() }));
  readonly payload = signal<unknown>(null);
  private readonly messages = inject(MessageService);
  readonly registry = inject(ScreenActionRegistry);
  private readonly keys = inject(CF_KEYMAP);
  readonly actions = ['save', 'nextPart', 'prevPart', 'simulateErrors'];
  readonly screenErrors = signal<readonly FieldMessage[]>([]);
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

  private readonly sums = computed(() => {
    const rows = this.lines().rows();
    return Object.fromEntries(totals.map(field => {
      const sum = rows.reduce((acc, row) => acc.plus(Decimal.from(row[field]) ?? Decimal.ZERO), Decimal.ZERO);
      return [field, sum.toNumber()];
    }));
  });

  constructor() {
    const enabled = this.ready.asReadonly();
    this.registry.register([
      { id: 'save', label: 'ACTION_SAVE', enabled, shortcut: this.keys.save, run: () => this.save() },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', enabled, shortcut: this.keys.nextPart,
        run: () => { this.parts.focusNext(this.current()); } },
      { id: 'prevPart', label: 'ACTION_PREV_PART', enabled, shortcut: this.keys.prevPart,
        run: () => { this.parts.focusPrev(this.current()); } },
      { id: 'simulateErrors', label: 'DEV_SIMULATE_SERVER_ERRORS', enabled, run: () => this.simulate() },
    ], { destroyRef: inject(DestroyRef) });

    // Wait for the grid's initial load, then stage one update and two additions for the error demo.
    afterNextRender(() => {
      this.lines().setCell(71, 'makingCharge', 50);
      for (const tag of SALE_TAGS.slice(1, 3)) this.lines().addRow(lookupPatch('tagId', tagLookup, tag), 'lookup');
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

  private save() {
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
  }
}
