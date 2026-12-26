import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { beforeEach, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { Permission, PermissionName } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { ApiService } from '../../../core/services/api.service';
import { LabelApi } from '../label/label-api';
import { LabelPrintService } from '../label/label-print.service';
import { TagEntry } from './tag-entry';

// The label of ONE piece on the tag page (D26).

type Row = Record<string, unknown>;
const get = vi.fn();
const post = vi.fn();
const labelApi = { print: vi.fn(), copies: vi.fn() };
const dialog = vi.fn();
let permissions: Set<PermissionName>;

const copy = (copyNo: number) => ({ copyNo, printedAt: '2026-12-24T09:00:00Z', printedBy: 'Asha' });
const ok = (data: unknown) => of({ success: true, data, messages: [], traceId: 't', timestamp: '' });
const stored = (over: Row = {}): Row => ({
  id: 7, tagNo: 'RG00007', status: 'IN_STOCK', rowVersion: 1, categoryId: 1, categoryName: 'Ring', metalType: 'GOLD',
  purityId: 2, purityCode: '22K', touchPercent: 91.6, grossWt: 5, stoneWt: 0, netWt: 5, fineWt: 4.58, makingType: 'PER_GRAM', makingValue: 350,
  supplierId: null, supplierName: null, costAmount: 1200, receivedOn: '2026-12-01', remarks: null, stones: [], huids: [], movements: [],
  labels: [], labelOutdated: false, ...over,
});

beforeEach(() => {
  permissions = new Set([Permission.stockView, Permission.stockEdit, Permission.stockViewCost]);
  for (const f of [get, post, labelApi.copies, dialog]) f.mockReset();
  dialog.mockResolvedValue(undefined);
  labelApi.print.mockReset().mockImplementation(async ([item]: [{ tagId: number; printedBefore: number }]) => ({
    labels: [{ tagId: item.tagId, copyNo: item.printedBefore + 1 }], printedAt: '2026-12-25T09:00:00Z', printedBy: 'Asha' }));
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]),
      { provide: ApiService, useValue: { get, post } }, { provide: LabelApi, useValue: labelApi }, { provide: LabelPrintService, useValue: { print: dialog } },
      { provide: SessionService, useValue: { can: (p: PermissionName) => permissions.has(p), session: signal(null) } },
    ],
  });
});

async function open(tag?: Row) {
  const fixture = TestBed.createComponent(TagEntry);
  if (tag) {
    get.mockReturnValue(ok(tag));
    fixture.componentRef.setInput('id', String(tag['id']));
  }
  await settle(fixture);
  return fixture;
}
async function settle(f: ComponentFixture<unknown>) {
  for (let i = 0; i < 3; i++) {
    await new Promise((r) => setTimeout(r));
    await f.whenStable();
  }
}
const ctrlP = async (f: ComponentFixture<TagEntry>) => {
  await f.componentInstance.registry.run('printLabel');
  await settle(f);
};
const el = (f: ComponentFixture<TagEntry>, field: string) => (f.nativeElement as HTMLElement).querySelector(`[data-cf-field="${field}"]`);
const button = (f: ComponentFixture<TagEntry>) => (f.nativeElement as HTMLElement).querySelector('[data-cf-action="printLabel"]');
async function type(f: ComponentFixture<TagEntry>) {
  f.componentInstance.header().set({
    categoryId: 1, categoryName: 'Ring', metalType: 'GOLD', purityId: 2, purityCode: '22K', touchPercent: 91.6, grossWt: 5, makingType: 'PER_GRAM', makingValue: 350,
  }, 'lookup');
  await settle(f);
}

it('prints a first label at once, and asks before every further one', async () => {
  const f = await open(stored());
  await ctrlP(f);
  expect(labelApi.print).toHaveBeenLastCalledWith([{ tagId: 7, printedBefore: 0 }]);
  expect(dialog).toHaveBeenCalledTimes(1);
  await ctrlP(f); // asks
  expect(dialog).toHaveBeenCalledTimes(1);
  expect(el(f, 'labelNotice')!.textContent).toContain('LABEL_ASK_AGAIN');
  await ctrlP(f);
  expect(labelApi.print).toHaveBeenLastCalledWith([{ tagId: 7, printedBefore: 1 }]);
  expect(dialog).toHaveBeenCalledTimes(2);
  await ctrlP(f); // the answer to the question was used up
  expect(dialog).toHaveBeenCalledTimes(2);
  expect(f.componentInstance.labelCopies().map((c) => c.copyNo)).toEqual([2, 1]);
});

it('after Save and next prints the piece the button names, while the new one is being typed', async () => {
  const f = await open();
  await ctrlP(f);
  expect(el(f, 'labelNotice')!.textContent).toContain('LABEL_NO_PIECE');
  await type(f);
  post.mockReturnValue(ok({ tag: stored(), warnings: [] }));
  await f.componentInstance.registry.run('saveAndNext');
  await settle(f);
  expect(f.componentInstance.tag()).toBeNull();
  await type(f);
  expect(f.componentInstance.hasUnsavedChanges()).toBe(true);
  expect(button(f)!.textContent).toContain('LABEL_PRINT_OF');
  const typed = f.componentInstance.header().value();
  await ctrlP(f);
  expect(labelApi.print).toHaveBeenCalledExactlyOnceWith([{ tagId: 7, printedBefore: 0 }]);
  expect(dialog).toHaveBeenCalledTimes(1);
  expect(f.componentInstance.header().value()).toEqual(typed);
  expect(f.componentInstance.hasUnsavedChanges()).toBe(true);
});

it('a stored piece with unsaved changes must be saved first; a sold one gets no label', async () => {
  const f = await open(stored());
  f.componentInstance.header().set({ grossWt: 6 }, 'user');
  await settle(f);
  await ctrlP(f);
  expect(el(f, 'labelNotice')!.textContent).toContain('LABEL_SAVE_FIRST');
  const sold = await open(stored({ id: 8, status: 'SOLD' }));
  await ctrlP(sold);
  expect(el(sold, 'labelNotice')!.textContent).toContain('LABEL_ONLY_IN_STOCK');
  expect(labelApi.print).not.toHaveBeenCalled();
});

it('a lost answer prints nothing and says so; the next try finds the real number and asks', async () => {
  const f = await open(stored());
  labelApi.print.mockRejectedValueOnce(new HttpErrorResponse({ status: 0 }));
  await ctrlP(f);
  expect(dialog).not.toHaveBeenCalled();
  expect(el(f, 'labelNotice')!.textContent).toContain('LABEL_NO_ANSWER');
  labelApi.print.mockRejectedValueOnce({ success: false, status: 409, traceId: 'x',
    messages: [{ code: 'LABEL_PRINTED_MEANWHILE', severity: 'ERROR', displayType: 'DIALOG', text: 'Meanwhile' }] });
  labelApi.copies.mockResolvedValue([copy(1)]);
  await ctrlP(f);
  expect(dialog).not.toHaveBeenCalled();
  expect(el(f, 'labelNotice')!.textContent).toContain('LABEL_ASK_AGAIN');
  await ctrlP(f);
  expect(labelApi.print).toHaveBeenLastCalledWith([{ tagId: 7, printedBefore: 1 }]);
  expect(dialog).toHaveBeenCalledTimes(1);
});

it('says when the label is out of date, until a new one is printed', async () => {
  const f = await open(stored({ labels: [copy(1)], labelOutdated: true }));
  expect(el(f, 'labelOutdated')!.textContent).toContain('LABEL_OUTDATED');
  await ctrlP(f);
  await ctrlP(f);
  expect(dialog).toHaveBeenCalledTimes(1);
  expect(el(f, 'labelOutdated')).toBeNull();
});

it('without stock.edit there is no button and Ctrl+P stays the browser\'s; an auditor still sees the prints', async () => {
  permissions = new Set([Permission.stockView]);
  const f = await open(stored({ labels: [copy(2), copy(1)] }));
  expect(button(f)).toBeNull();
  expect(f.componentInstance.registry.actions().some((a) => a.id === 'printLabel')).toBe(false);
  expect((f.nativeElement as HTMLElement).querySelectorAll('[data-cf-part="labels"] tbody tr')).toHaveLength(2);
});
