import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { beforeEach, expect, it, vi } from 'vitest';
import { Permission, PermissionName } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { ApiService } from '../../../core/services/api.service';
import { PurchaseApi } from '../../purchases/purchase-api';
import { provideCfUi } from '../../../cf-ui.providers';
import { TagEntry } from './tag-entry';

type Row = Record<string, unknown>;

const get = vi.fn();
const post = vi.fn();
const line = vi.fn();
let permissions: Set<PermissionName>;

const MANAGER: PermissionName[] = [Permission.stockView, Permission.stockEdit, Permission.stockMove, Permission.stockViewCost];

beforeEach(() => {
  get.mockReset();
  post.mockReset();
  line.mockReset();
  permissions = new Set(MANAGER);
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]),
      { provide: ApiService, useValue: { get, post } },
      { provide: PurchaseApi, useValue: { line } },
      { provide: SessionService, useValue: { can: (p: PermissionName) => permissions.has(p) } },
    ],
  });
});

const ok = (data: unknown) => of({ success: true, data, messages: [], traceId: 't', timestamp: '' });

/** A stored tag as GET api/stock/tags/{id} returns it. */
function storedTag(over: Row = {}): Row {
  return {
    id: 7, tagNo: 'RG00007', status: 'IN_STOCK', rowVersion: 1, categoryId: 1, categoryName: 'Ring', metalType: 'GOLD',
    purityId: 2, purityCode: '22K', touchPercent: 91.6, grossWt: 5, stoneWt: 0, netWt: 5, fineWt: 4.58,
    makingType: 'PER_GRAM', makingValue: 350, supplierId: null, supplierName: null, costAmount: 1200,
    receivedOn: '2026-12-01', remarks: null, stones: [], huids: [], movements: [], ...over,
  };
}

async function render(id?: number) {
  const fixture = TestBed.createComponent(TagEntry);
  if (id !== undefined) fixture.componentRef.setInput('id', String(id));
  await fixture.whenStable();
  return { fixture, tag: fixture.componentInstance };
}

/** A complete new piece: category, purity (with its touch), weight and making. */
async function typeNewPiece(tag: TagEntry, fixture: { whenStable(): Promise<unknown> }) {
  tag.header().set({
    categoryId: 1, categoryName: 'Ring', metalType: 'GOLD', purityId: 2, purityCode: '22K', touchPercent: 91.6,
    grossWt: 5, makingType: 'PER_GRAM', makingValue: 350,
  }, 'lookup');
  await fixture.whenStable();
}

it('rounds each carat line to grams, sums the rounded lines, and derives net and fine like the server', async () => {
  const { fixture, tag } = await render();
  await typeNewPiece(tag, fixture);
  const stones = tag.stones();
  // 0.333 ct → 0.0666 g → 0.067 (per line); 0.5 g stays 0.5; priced line: 0.333 × 50000 = 16650.00.
  stones.addRow({ stoneTypeId: 1, weight: 0.333, weightUnit: 'CT', rate: 50000 });
  stones.addRow({ stoneTypeId: 2, weight: 0.5, weightUnit: 'G', amount: 120 });
  await fixture.whenStable();

  const rows = stones.rows();
  expect(rows.map((r) => r['weightG'])).toEqual([0.067, 0.5]);
  expect(rows.map((r) => r['amount'])).toEqual([16650, 120]);
  const v = tag.header().value();
  expect(v['stoneWt']).toBe(0.567);
  expect(v['netWt']).toBe(4.433);
  // 4.433 × 91.6 / 100 = 4.060628 → 4.061
  expect(v['fineWt']).toBe(4.061);
});

it('sends one payload, then shows the saved tag in Edit', async () => {
  const { fixture, tag } = await render();
  await typeNewPiece(tag, fixture);
  tag.huids().addRow({ huid: 'AB12CD' });
  await fixture.whenStable();
  post.mockReturnValue(ok({ tag: storedTag({ huids: [{ id: 3, huid: 'AB12CD', rowVersion: 1 }] }), warnings: [] }));

  await tag.registry.run('save');
  await fixture.whenStable();

  expect(post).toHaveBeenCalledOnce();
  const [endpoint, body] = post.mock.calls[0] as [string, { header: Row; stones: Row; huids: { add: Row[] } }];
  expect(endpoint).toBe('stock/tags/save');
  expect(body.header).toMatchObject({ id: null, categoryId: 1, purityId: 2, grossWt: 5, stoneWt: 0, netWt: 5, fineWt: 4.58 });
  // Display-only fields stay home.
  expect(body.header).not.toHaveProperty('categoryName');
  expect(body.header).not.toHaveProperty('tagNo');
  expect(body.huids.add.map((r) => r['huid'])).toEqual(['AB12CD']);
  expect(tag.mode()).toBe('Edit');
  expect(tag.tag()?.['tagNo']).toBe('RG00007');
  expect(tag.lastSaved()).toBe('RG00007');
});

it('routes server messages to the header field and to the stone cell', async () => {
  const { fixture, tag } = await render();
  await typeNewPiece(tag, fixture);
  tag.stones().addRow({ stoneTypeId: 1, weight: 1, weightUnit: 'CT' });
  await fixture.whenStable();
  post.mockReturnValue(throwError(() => ({
    success: false, data: null, traceId: 't', timestamp: '',
    messages: [
      { code: 'NET_WEIGHT_NOT_POSITIVE', field: 'header.grossWt', displayType: 'INLINE', severity: 'ERROR', text: 'Too light' },
      { code: 'STONE_TYPE_NOT_FOUND', field: 'stones.add[0].stoneTypeId', displayType: 'INLINE', severity: 'ERROR', text: 'Pick one' },
    ],
  })));

  await tag.registry.run('save');
  await fixture.whenStable();

  expect(tag.headerMessages().map((m) => m.field)).toEqual(['grossWt']);
  const stones = tag.stones();
  const key = stones.keyOf(stones.saveObj().add[0]);
  expect(tag.stoneErrors().get(`${key}:stoneTypeId`)?.text).toBe('Pick one');
  expect(tag.mode()).toBe('Add');
});

it('Save and next keeps the tray (category, purity, making) and clears the piece', async () => {
  const { fixture, tag } = await render();
  await typeNewPiece(tag, fixture);
  tag.stones().addRow({ stoneTypeId: 1, weight: 0.1, weightUnit: 'CT' });
  await fixture.whenStable();
  post.mockReturnValue(ok({ tag: storedTag(), warnings: ['HUID_MISSING'] }));

  await tag.registry.run('saveAndNext');
  await fixture.whenStable();

  const v = tag.header().value();
  expect(tag.mode()).toBe('Add');
  expect(v).toMatchObject({ categoryId: 1, purityId: 2, touchPercent: 91.6, makingType: 'PER_GRAM', makingValue: 350 });
  expect(v['grossWt']).toBeNull();
  expect(tag.stones().rows().filter((r) => r['weight'] != null)).toHaveLength(0);
  expect(tag.warnings()).toHaveLength(1);
});

it('opens a sold tag read-only, with no remove / transfer panel', async () => {
  get.mockReturnValue(ok(storedTag({ status: 'SOLD' })));
  const { fixture, tag } = await render(7);
  fixture.detectChanges();

  expect(get).toHaveBeenCalledWith('stock/tags/7');
  expect(tag.mode()).toBe('Detail');
  expect(tag.showMove()).toBe(false);
  expect(tag.registry.list().find((a) => a.id === 'save')?.enabled).toBe(false);
});

it('hides cost from a user without stock.viewCost', async () => {
  permissions = new Set([Permission.stockView, Permission.stockEdit]);
  get.mockReturnValue(ok(storedTag({ costAmount: undefined })));
  const { fixture, tag } = await render(7);
  fixture.detectChanges();

  expect(tag.header().engine.stateOf('costAmount')?.visible).toBe(false);
  expect((fixture.nativeElement as HTMLElement).querySelector('[data-cf-field="costAmount"]')).toBeNull();
});

it('starts from the Remove reason a stock count wrote, and removes only when the person presses Remove (D20)', async () => {
  const reason = 'Missing at stock count 12 (24/12/2026)';
  vi.spyOn(TestBed.inject(Location), 'getState').mockReturnValue({ removeReason: reason });
  get.mockReturnValue(ok(storedTag()));
  post.mockReturnValue(ok(null));
  const { fixture, tag } = await render(7);
  await new Promise((r) => setTimeout(r));
  await fixture.whenStable();
  expect(tag.moveValue()['reason']).toBe(reason);
  expect(post).not.toHaveBeenCalled();
  await tag.remove();
  expect(post).toHaveBeenCalledWith('stock/tags/7/remove', { rowVersion: 1, reason });
});

it.each([
  ['a cashier (Detail)', [Permission.stockView], 'SOLD'],
  ['a manager (Edit, the field read-only)', MANAGER, 'IN_STOCK'],
] as const)('shows the status in words, never the stored code, to %s', async (_, can, status) => {
  permissions = new Set(can);
  get.mockReturnValue(ok(storedTag({ status })));
  const { fixture } = await render(7);
  fixture.detectChanges();
  await fixture.whenStable();
  const field = (fixture.nativeElement as HTMLElement).querySelector('.cf-field[data-cf-field="status"]') as HTMLElement;
  const shown = [field.textContent ?? '', ...[...field.querySelectorAll('input')].map((i) => i.value)].join(' ');
  expect(shown).toContain(`TAG_STATUS_${status}`); // the text's key: tests have no texts, the app shows its words
  expect(shown.replace(`TAG_STATUS_${status}`, '')).not.toContain(status);
});

it('a new piece sends the same save key on every try, "Save and next" starts a new key, an edit sends none', async () => {
  const { fixture, tag } = await render();
  await typeNewPiece(tag, fixture);
  const lost = { success: false, data: null, traceId: 't', timestamp: '',
    messages: [{ code: 'NETWORK_ERROR', displayType: 'DIALOG', severity: 'ERROR', text: 'No answer' }] };
  const keyOf = (call: number) => (post.mock.calls[call][1] as { header: Row }).header['saveKey'];

  post.mockReturnValueOnce(throwError(() => lost)); // the answer was lost: the piece may or may not be stored
  await tag.registry.run('save');
  post.mockReturnValueOnce(ok({ tag: storedTag(), warnings: [] }));
  await tag.registry.run('saveAndNext');
  await fixture.whenStable();
  expect(keyOf(0)).toMatch(/^[0-9a-f-]{36}$/);
  expect(keyOf(1)).toBe(keyOf(0)); // the repeat: the server answers the piece it stored, never a second one

  await typeNewPiece(tag, fixture);
  post.mockReturnValueOnce(ok({ tag: storedTag({ id: 8, tagNo: 'RG00008' }), warnings: [] }));
  await tag.registry.run('save');
  await fixture.whenStable();
  expect(keyOf(2)).toMatch(/^[0-9a-f-]{36}$/);
  expect(keyOf(2)).not.toBe(keyOf(0)); // the next piece on the tray is a new piece

  expect(tag.mode()).toBe('Edit');
  post.mockReturnValueOnce(ok({ tag: storedTag({ id: 8, tagNo: 'RG00008', rowVersion: 2 }), warnings: [] }));
  await tag.registry.run('save');
  expect(keyOf(3)).toBeNull();
});

/** What GET api/purchases/lines/{id} answers (D27). */
const billLine = (over: Row = {}) => ({
  lineId: 11, lineNo: 1, billId: 4, billNo: 'MAIN/P2627/000001', supplierId: 9, supplierName: 'Shree', categoryId: 1, categoryName: 'Ring', purityId: 2,
  purityCode: '22K', metalType: 'GOLD', touchPercent: 91.6, defaultMakingType: 'PER_GRAM', defaultMakingValue: 350, pieces: 10, piecesLeft: 2, netWtLeft: 9.9, ...over,
});

it('from a purchase bill: the bill\'s fields are locked, the line is sent, and "save and next" goes on until nothing is left', async () => {
  line.mockResolvedValueOnce(billLine()).mockResolvedValueOnce(billLine({ piecesLeft: 1, netWtLeft: 4.9 })).mockResolvedValueOnce(billLine({ piecesLeft: 0 }));
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(TagEntry);
  fixture.componentRef.setInput('line', '11');
  const tag = fixture.componentInstance;
  const settle = async () => { for (let i = 0; i < 4; i++) { await new Promise((r) => setTimeout(r)); await fixture.whenStable(); } };
  await settle();
  expect(line).toHaveBeenCalledWith(11);
  expect(tag.header().value()).toMatchObject({ categoryId: 1, purityId: 2, touchPercent: 91.6, supplierId: 9, makingValue: 350 });
  const access = (name: string) => tag.entity().fields.find((f) => f.name === name)!.modes?.Add;
  expect(['categoryId', 'purityId', 'supplierId', 'costAmount'].map(access)).toEqual(['read', 'read', 'read', 'read']);

  post.mockReturnValue(ok({ tag: storedTag({ purchaseLineId: 11 }), warnings: [] }));
  for (const gross of [5, 4.9]) {
    tag.header().set({ grossWt: gross }, 'user');
    await settle();
    await tag.registry.run('saveAndNext');
    await settle();
  }
  const sent = post.mock.calls.map((c) => (c[1] as { header: Row }).header);
  expect(sent.map((h) => [h['purchaseLineId'], h['grossWt']])).toEqual([[11, 5], [11, 4.9]]);
  expect(sent[0]['saveKey']).not.toBe(sent[1]['saveKey']);
  expect(navigate).toHaveBeenCalledWith(['/purchases', 4]);
});

it('a bill that could not be read never becomes a piece without its bill', async () => {
  line.mockRejectedValue({ success: false, data: null, messages: [], status: 0, traceId: 't', timestamp: '' });
  const fixture = TestBed.createComponent(TagEntry);
  fixture.componentRef.setInput('line', '11');
  await new Promise((r) => setTimeout(r));
  await fixture.whenStable();
  expect(fixture.componentInstance.editable()).toBe(false);
  expect(fixture.componentInstance.summaryMessages().join()).toContain('TAG_BILL_NOT_LOADED');
});
