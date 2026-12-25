import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { beforeEach, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { SessionService } from '../../../core/auth/session.service';
import { MessageService } from '../../../core/services/message.service';
import { LabelApi, LabelCheck } from '../label/label-api';
import { LabelPrintService } from '../label/label-print.service';
import { StockList } from './stock-list';

// Labels for the filtered list (D26).

const api = { check: vi.fn(), print: vi.fn() };
const dialog = vi.fn();
let mayEdit: boolean;
const items = (n: number, printedBefore = 0) => Array.from({ length: n }, (_, i) => ({ tagId: i + 1, printedBefore }));
const answer = (over: Partial<LabelCheck> = {}): LabelCheck => ({ without: 3, with: 2, notInStock: 1, max: 500, items: items(3), firstTagNo: 'RG00001', lastTagNo: 'RG00003', ...over });

beforeEach(() => {
  mayEdit = true;
  dialog.mockReset().mockResolvedValue(undefined);
  api.check.mockReset().mockResolvedValue(answer());
  api.print.mockReset().mockImplementation(async (list: unknown[]) => ({ labels: list }));
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]),
      { provide: LabelApi, useValue: api }, { provide: LabelPrintService, useValue: { print: dialog } },
      { provide: SessionService, useValue: { can: () => mayEdit, session: signal({ branchName: 'Main' }), accessToken: signal(null) } },
    ],
  });
});

async function settle(f: ComponentFixture<unknown>) {
  for (let i = 0; i < 4; i++) {
    f.detectChanges();
    await new Promise((r) => setTimeout(r));
  }
}
async function open() {
  const f = TestBed.createComponent(StockList);
  document.body.append(f.nativeElement); // focus needs a page
  await settle(f);
  return f;
}
const run = async (f: ComponentFixture<StockList>, id: string) => {
  await f.componentInstance.registry.run(id);
  await settle(f);
};
const panel = (f: ComponentFixture<StockList>) => (f.nativeElement as HTMLElement).querySelector<HTMLElement>('[data-cf-part="labels"]');
const field = (f: ComponentFixture<StockList>, name: string) => (f.nativeElement as HTMLElement).querySelector(`[data-cf-field="${name}"]`);

it('the first Ctrl+P shows the number for the filter, the second prints only pieces without a label', async () => {
  const f = await open();
  await run(f, 'printLabels');
  expect(api.check).toHaveBeenCalledExactlyOnceWith(f.componentInstance.query(), false);
  expect(f.componentInstance.labelView()).toMatchObject({ now: 3, later: 0, with: 2, notInStock: 1 });
  expect(document.activeElement).toBe(panel(f));
  expect(api.print).not.toHaveBeenCalled();
  await run(f, 'printLabels');
  expect(api.print).toHaveBeenCalledExactlyOnceWith(items(3));
  expect(dialog).toHaveBeenCalledTimes(1);
  expect(panel(f)).toBeNull();
  expect(field(f, 'labelsDone')!.textContent).toContain('LABELS_OPENED');
});

it('after a print shows the first and last number, until the next print: the roll may have stopped in the middle', async () => {
  const resolve = vi.spyOn(TestBed.inject(MessageService), 'resolve');
  const f = await open();
  await run(f, 'printLabels');
  await run(f, 'printLabels');
  expect(resolve).toHaveBeenCalledWith('LABELS_RANGE', { first: 'RG00001', last: 'RG00003', key: 'Ctrl+P', reprints: 'Alt+I' });
  expect(field(f, 'labelsRange')!.textContent).toContain('LABELS_RANGE');
  // It is still there while the filter is set and the labels are counted again.
  f.componentInstance.query.update((q) => ({ ...q, filters: { tagNo: { op: 'between', value: 'RG00002', value2: 'RG00003' } } }));
  await settle(f);
  await run(f, 'printLabels');
  await run(f, 'labelReprints');
  expect(field(f, 'labelsRange')).not.toBeNull();
  // A refusal counted nothing, so there is nothing to go on with.
  api.print.mockRejectedValueOnce({ success: false, status: 409, traceId: 'x',
    messages: [{ code: 'LABEL_NOT_IN_STOCK', severity: 'ERROR', displayType: 'DIALOG', text: 'Sold' }] });
  await run(f, 'printLabels');
  expect(field(f, 'labelsRange')).toBeNull();
});

it('Enter, which a scanner sends, prints nothing: not on the panel and not on its button', async () => {
  const f = await open();
  await run(f, 'printLabels');
  for (const target of [panel(f)!, panel(f)!.querySelector('button')!]) {
    const enter = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true });
    target.dispatchEvent(enter);
    // A browser turns Enter on a button into a click unless the keydown was prevented.
    expect(enter.defaultPrevented).toBe(true);
  }
  await settle(f);
  expect(api.print).not.toHaveBeenCalled();
});

it('reprints only after they were chosen, and a new filter closes the panel', async () => {
  const f = await open();
  await run(f, 'printLabels');
  api.check.mockResolvedValue(answer({ items: [...items(3), { tagId: 9, printedBefore: 1 }, { tagId: 10, printedBefore: 2 }] }));
  await run(f, 'labelReprints');
  expect(api.check).toHaveBeenLastCalledWith(expect.anything(), true);
  expect(f.componentInstance.labelView()).toMatchObject({ now: 5, reprints: true });
  f.componentInstance.query.update((q) => ({ ...q, sort: [{ field: 'tagNo', dir: 'desc' }] }));
  await settle(f);
  expect(panel(f)).toBeNull();
  await run(f, 'printLabels'); // back to the default
  expect(api.check).toHaveBeenLastCalledWith(expect.anything(), false);
  expect(api.print).not.toHaveBeenCalled();
});

it('over 500: the first 500 without a label and says what is left; with reprints the list must be filtered', async () => {
  api.check.mockResolvedValue(answer({ without: 620, items: items(500) }));
  const f = await open();
  await run(f, 'printLabels');
  expect(f.componentInstance.labelView()).toMatchObject({ now: 500, later: 120, tooMany: false });
  await run(f, 'labelReprints');
  expect(f.componentInstance.labelView()).toMatchObject({ now: 0, tooMany: true });
  await run(f, 'printLabels');
  expect(api.print).not.toHaveBeenCalled();
});

it('a lost answer prints nothing, says so, and the next Ctrl+P counts again', async () => {
  const f = await open();
  await run(f, 'printLabels');
  api.print.mockRejectedValueOnce(new HttpErrorResponse({ status: 0 }));
  await run(f, 'printLabels');
  expect(dialog).not.toHaveBeenCalled();
  expect(field(f, 'labelError')!.textContent).toContain('LABEL_NO_ANSWER');
  expect(field(f, 'labelsRange')!.textContent).toContain('LABELS_RANGE');
  expect(panel(f)).toBeNull();
  await run(f, 'printLabels');
  expect(api.check).toHaveBeenCalledTimes(2);
});

it('without stock.edit there is nothing to print with', async () => {
  mayEdit = false;
  const f = await open();
  expect(f.componentInstance.registry.actions().some((a) => a.shortcut === 'Ctrl+P')).toBe(false);
  expect((f.nativeElement as HTMLElement).querySelector('[data-cf-action="printLabels"]')).toBeNull();
});
