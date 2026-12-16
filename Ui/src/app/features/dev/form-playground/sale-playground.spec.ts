import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideCfLookupSource } from '@cf/ui/core';
import { expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { FakePartyLookupSource } from './fake-party-lookup.source';
import { SalePlayground } from './sale-playground';

function setup() {
  TestBed.configureTestingModule({ providers: [
    provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideCfLookupSource(FakePartyLookupSource),
  ] });
  return TestBed.createComponent(SalePlayground);
}

it('routes both error paths by key, recalculates header totals and logs a single document', async () => {
  const f = setup();
  await f.whenStable();
  const sale = f.componentInstance;
  const grid = sale.lines();
  expect(grid.saveObj().add).toHaveLength(2);
  expect(grid.saveObj().update).toHaveLength(1);
  expect(sale.header().value()['amount']).toBe(159300);
  grid.query.set({ ...grid.query(), sort: [{ field: 'grossWt', dir: 'asc' }] });
  await sale.registry.run('simulateErrors');
  await f.whenStable();
  const second = grid.keyOf(grid.saveObj().add[1]);
  expect(grid.cellErrors().get(second + ':grossWt')).toBe('SALE_GROSS_ERROR');
  expect(grid.cellErrors().get('71:makingCharge')).toBe('SALE_MAKING_ERROR');
  grid.setCell(second, 'grossWt', 5.65);
  grid.setCell(71, 'makingCharge', 100);
  sale.header().set({ rate: 6000 });
  await f.whenStable();
  expect(grid.valid()).toBe(true);
  expect(sale.header().value()['amount']).toBe(153100);
  const log = vi.spyOn(console, 'info').mockImplementation(() => undefined);
  try {
    await sale.registry.run('save');
    expect(log).toHaveBeenCalledExactlyOnceWith('[sale-playground] save', {
      header: sale.header().value(), lines: grid.saveObj(),
    });
  } finally { log.mockRestore(); }
});

it('moves from the header to the first line and commits a closed select with Enter', async () => {
  const f = setup();
  await f.whenStable();
  const sale = f.componentInstance;
  const fireEnter = () => document.activeElement!.dispatchEvent(
    new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
  sale.header().focusLast();
  fireEnter();
  await f.whenStable();
  expect(document.activeElement?.getAttribute('data-cf-field')).toBe('tagId');
  sale.lines().focusCell(71, 'purity');
  fireEnter();
  await f.whenStable();
  expect(document.activeElement?.tagName).toBe('MAT-SELECT');
  fireEnter();
  await f.whenStable();
  expect(document.activeElement?.getAttribute('data-cf-field')).toBe('makingCharge');
});

it('buffers a fast scan on the blank row and commits the exact tag and mapped fields together', async () => {
  const f = setup();
  await f.whenStable();
  const sale = f.componentInstance;
  const root = f.nativeElement as HTMLElement;
  const cell = root.querySelector<HTMLElement>('tbody tr:last-child [data-cf-field="tagId"]')!;
  cell.focus();
  for (const key of [...'T0004', 'Enter']) {
    cell.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
  }
  expect(sale.parts.submitAll()).toBe(false);
  await f.whenStable();
  await vi.waitFor(() => expect(sale.lines().saveObj().add).toHaveLength(3));
  await f.whenStable();
  expect(sale.lines().saveObj().add[2]).toMatchObject({
    tagId: 4, tagNo: 'T0004', grossWt: 12.345, netWt: 12, fineWt: 10.992, amount: 78000,
  });
  expect(document.activeElement?.getAttribute('data-cf-field')).toBe('grossWt');
  await sale.registry.run('nextPart');
  expect(document.activeElement?.closest('[data-cf-part]')?.getAttribute('data-cf-part')).toBe('header');
});

it('shows the error summary only after a save attempt, names the line and jumps to the cell', async () => {
  const f = setup();
  await f.whenStable();
  const sale = f.componentInstance;
  const root = f.nativeElement as HTMLElement;
  expect(root.querySelector('cf-error-summary')).toBeNull();
  expect(root.querySelector('cf-status-bar')?.textContent).toContain('SALE_STATUS_UNSAVED');
  const second = sale.lines().keyOf(sale.lines().saveObj().add[1])!;
  sale.lines().setCell(second, 'grossWt', null);
  await sale.registry.run('save');
  await f.whenStable();
  const items = [...root.querySelectorAll<HTMLButtonElement>('cf-error-summary button')];
  expect(items.map(b => b.textContent)).toEqual([expect.stringContaining('SALE_LINE_NO')]);
  expect(sale.summaryErrors()[0]).toMatchObject({ part: 'lines', rowKey: second, field: 'grossWt' });
  sale.header().focusField('rate');
  items[0].click();
  await f.whenStable();
  expect(document.activeElement?.getAttribute('data-cf-field')).toBe('grossWt');
});
