import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { CfConfirm } from '@cf/ui/templates';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../../cf-ui.providers';
import { SessionService } from '../../../../core/auth/session.service';
import { MessageService } from '../../../../core/services/message.service';
import { csvCell } from '../../../../shared/csv-file';
import { ImportApi, ImportCheck, ImportPiece, ImportSetup } from '../import-api';
import { ImportList } from '../import-list/import-list';
import { StockImport } from './stock-import';

const SETUP: ImportSetup = {
  columns: ['tag_no', 'category', 'purity', 'gross_wt'], required: ['category', 'purity', 'gross_wt'], maxBytes: 5 * 1024 * 1024, maxRows: 10_000,
  categories: [{ code: 'RING', name: 'વીંટી', metalType: 'GOLD' }], purities: [{ code: '22K', name: '22K', metalType: 'GOLD' }], stoneTypes: [],
};
const GOOD: ImportCheck = {
  rows: 4320, emptyRows: 2, badRows: 0, problemCount: 0, problems: [], warnings: [], numbers: [{ prefix: 'RG', next: 'RG04321' }],
  byPurity: [{ purityCode: '22K', metalType: 'GOLD', pieces: 4320, grossWt: 21456.78, netWt: 21000.5, fineWt: 19236.458 }],
  oldestDate: '2019-04-03', newestDate: '2026-12-20', fingerprint: 'abc',
};
const BAD: ImportCheck = {
  ...GOOD, badRows: 2, problemCount: 3, fingerprint: null, problems: [
    { row: 2, column: 'gross_wt', value: '1,5', code: 'X', text: 'A number with a comma' },
    { row: 7, column: 'remarks', value: '=HYPERLINK("http://x")', code: 'Y', text: 'Say "why"' },
    { row: null, column: null, value: null, code: 'Z', text: 'The whole file' },
  ],
};
const RESULT = { id: 3, pieces: 4320, byPurity: GOOD.byPurity, alreadyDone: false };
const api = { setup: vi.fn(), check: vi.fn(), import: vi.fn(), list: vi.fn(), pieces: vi.fn() };

/** What the browser would offer as downloads. */
let downloads: { name: string; blob: Blob }[];

beforeEach(() => {
  api.setup.mockReset().mockResolvedValue(SETUP);
  api.check.mockReset().mockResolvedValue(GOOD);
  api.import.mockReset().mockResolvedValue(RESULT);
  api.list.mockReset();
  api.pieces.mockReset();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]), { provide: ImportApi, useValue: api },
      { provide: SessionService, useValue: { can: () => true, session: signal({ branchName: 'Main' }), accessToken: signal('t') } },
    ],
  });
  const messages = TestBed.inject(MessageService);
  const resolve = messages.resolve.bind(messages);
  vi.spyOn(messages, 'resolve').mockImplementation((code, params, field) =>
    ({ ...resolve(code, params, field), text: params ? `${code}(${Object.values(params).join('|')})` : code }));
  vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  downloads = [];
  let blob: Blob;
  URL.createObjectURL = (b) => { blob = b as Blob; return 'blob:x'; };
  URL.revokeObjectURL = () => undefined;
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { downloads.push({ name: this.download, blob }); });
});

async function settle(fixture: ComponentFixture<unknown>) {
  for (let i = 0; i < 4; i++) {
    await new Promise((r) => setTimeout(r));
    await fixture.whenStable();
  }
}
async function open() {
  const f = TestBed.createComponent(StockImport);
  document.body.append(f.nativeElement);
  await settle(f);
  return f;
}
/** Chooses a file as the file window would. */
async function choose(f: ComponentFixture<StockImport>, name = 'stock.csv', text = 'category,purity,gross_wt\nRING,22K,5') {
  await f.componentInstance.choose({ files: [new File([text], name)], value: name } as unknown as HTMLInputElement);
  await settle(f);
}
const run = async (f: ComponentFixture<unknown>, id: string) => {
  const answer = await TestBed.inject(ScreenActionRegistry).run(id);
  await settle(f);
  return answer;
};
const field = (f: ComponentFixture<unknown>, name: string): string | null => f.nativeElement.querySelector(`[data-cf-field="${name}"]`)?.textContent.trim() ?? null;
const button = (f: ComponentFixture<unknown>, id: string): HTMLButtonElement | null => f.nativeElement.querySelector(`button[data-cf-action="${id}"]`);
/** A refusal as the interceptor hands it over: the server's envelope with the HTTP status. */
const refused = (status: number, code: string) =>
  ({ success: false, data: null, status, traceId: 'T', messages: [{ code, text: `${code} text`, severity: 'ERROR', displayType: 'DIALOG', field: null, params: null }] });

describe('StockImport', () => {
  it('says how to save the file and to try it in a practice client first', async () => {
    const f = await open();
    for (const text of ['IMPORT_HOW', 'IMPORT_PRACTICE', 'IMPORT_BACKUP', 'RING (વીંટી)']) expect(f.nativeElement.textContent).toContain(text);
    expect(button(f, 'check')!.disabled).toBe(true);
    expect(button(f, 'run')!.disabled).toBe(true);
  });

  it('shows every problem of a check, and does not import', async () => {
    api.check.mockResolvedValue(BAD);
    const f = await open();
    await choose(f);
    await run(f, 'check');
    expect(field(f, 'outcome')).toContain('IMPORT_CHECKED_BAD(3|2)');
    const grid = f.nativeElement.querySelector('[data-cf-part="problems"]').textContent;
    for (const text of ['gross_wt', '1,5', 'A number with a comma', 'The whole file']) expect(grid).toContain(text);
    expect(f.nativeElement.querySelector('[data-cf-part="sums"]').textContent).toContain('IMPORT_SUMS_PARTLY(2)');
    expect(button(f, 'run')!.disabled).toBe(true);
    expect(await run(f, 'run')).toEqual({ ok: false, reason: 'disabled' });
    expect(api.import).not.toHaveBeenCalled();
  });

  it('imports only after a good check and a second F9, with the very bytes that were checked', async () => {
    const f = await open();
    await choose(f);
    expect(button(f, 'run')!.disabled).toBe(true); // chosen, not checked
    await run(f, 'check');
    const sums = f.nativeElement.querySelector('[data-cf-part="sums"]').textContent;
    for (const text of ['4,320', '21,456.780', '19,236.458', 'IMPORT_DATES(03/04/2019|20/12/2026)', 'IMPORT_NEXT_NUMBERS(RG04321)', 'IMPORT_EMPTY_ROWS(2)']) expect(sums).toContain(text);
    await run(f, 'run');
    expect(f.nativeElement.querySelector('[data-cf-part="confirm"]').textContent).toContain('IMPORT_RUN_ASK(4,320|Main)');
    expect(api.import).not.toHaveBeenCalled();
    await run(f, 'cancelRun');
    expect(f.nativeElement.querySelector('[data-cf-part="confirm"]')).toBeNull();
    await run(f, 'run');
    await run(f, 'confirmRun');
    const [bytes, key, fingerprint, name] = api.import.mock.calls[0];
    expect(bytes).toBe(api.check.mock.calls[0][0]);
    expect([fingerprint, name]).toEqual(['abc', 'stock.csv']);
    expect(key).toMatch(/^[0-9a-f-]{36}$/);
    expect(field(f, 'done')).toContain('IMPORT_DONE(3|4,320)');
    expect(button(f, 'run')!.disabled).toBe(true); // not a second time
    expect(button(f, 'check')!.disabled).toBe(true);
  });

  it('a new file clears the old result, also when it is too big or its check is still running', async () => {
    const f = await open();
    await choose(f);
    await run(f, 'check');
    expect(button(f, 'run')!.disabled).toBe(false);
    await choose(f, 'new.csv');
    expect(field(f, 'fileName')).toBe('new.csv');
    expect(field(f, 'outcome')).toBeNull();
    expect(f.nativeElement.querySelector('[data-cf-part="sums"]')).toBeNull();
    expect(button(f, 'run')!.disabled).toBe(true);

    // A late answer about the old file must not make the new one importable.
    let answer!: (c: ImportCheck) => void;
    api.check.mockReturnValue(new Promise((r) => { answer = r; }));
    const checking = run(f, 'check');
    await choose(f, 'newer.csv');
    answer(GOOD);
    await checking;
    await settle(f);
    expect(f.componentInstance.check()).toBeNull();
    expect(button(f, 'run')!.disabled).toBe(true);

    await f.componentInstance.choose({ files: [{ name: 'big.csv', size: SETUP.maxBytes + 1 }], value: '' } as unknown as HTMLInputElement);
    await settle(f);
    expect(field(f, 'error')).toContain('IMPORT_TOO_BIG(5)');
    expect(f.componentInstance.file()).toBeNull();
  });

  it('shows a jump of the tag numbers apart from the other warnings, and still imports', async () => {
    api.check.mockResolvedValue({ ...GOOD, warnings: [{ code: 'J', text: 'Row 12, RG90001', important: true }, { code: 'N', text: 'No HUID: 4', important: false }] });
    const f = await open();
    await choose(f);
    await run(f, 'check');
    expect(field(f, 'jump')).toContain('Row 12, RG90001');
    expect(f.nativeElement.querySelector('[data-cf-part="warnings"]').textContent).toContain('No HUID: 4');
    expect(button(f, 'run')!.disabled).toBe(false);
  });

  it('after a lost answer F9 sends the same key again, and leaving asks', async () => {
    api.import.mockRejectedValueOnce(new HttpErrorResponse({ status: 0 })).mockResolvedValueOnce({ ...RESULT, alreadyDone: true });
    const ask = vi.spyOn(TestBed.inject(CfConfirm), 'ask').mockResolvedValue(false);
    const f = await open();
    expect(f.componentInstance.mayLeave()).toBe(true);
    await choose(f);
    await run(f, 'check');
    await run(f, 'run');
    await run(f, 'confirmRun');
    expect(field(f, 'error')).toContain('IMPORT_NO_ANSWER');
    expect(await f.componentInstance.mayLeave()).toBe(false);
    expect(ask).toHaveBeenCalledOnce();
    await run(f, 'run');
    expect(api.import.mock.calls[1]).toEqual(api.import.mock.calls[0]);
    expect(field(f, 'done')).toContain('IMPORT_DONE_EARLIER(3|4,320)');
    expect(f.componentInstance.mayLeave()).toBe(true);
  });

  it('asks for a new check when something changed, but keeps it while a stock count is open', async () => {
    const f = await open();
    await choose(f);
    await run(f, 'check');
    api.import.mockRejectedValueOnce(refused(409, 'STOCK_IMPORT_COUNT_OPEN')).mockRejectedValueOnce(refused(409, 'STOCK_IMPORT_CHECK_AGAIN'));
    await run(f, 'run');
    await run(f, 'confirmRun');
    expect(field(f, 'error')).toContain('STOCK_IMPORT_COUNT_OPEN text');
    expect(button(f, 'run')!.disabled).toBe(false);
    await run(f, 'run');
    await run(f, 'confirmRun');
    expect(field(f, 'error')).toContain('STOCK_IMPORT_CHECK_AGAIN text');
    expect(button(f, 'run')!.disabled).toBe(true);
    expect(button(f, 'check')!.disabled).toBe(false);
  });

  it('downloads the template and the problems, with nothing that Excel would run', async () => {
    api.check.mockResolvedValue(BAD);
    const f = await open();
    await run(f, 'template');
    await choose(f);
    await run(f, 'check');
    await run(f, 'download');
    expect(downloads.map((d) => d.name)).toEqual(['stock-template.csv', 'stock-problems.csv']);
    const bytes = new Uint8Array(await downloads[0].blob.arrayBuffer());
    expect([...bytes.slice(0, 3)]).toEqual([0xef, 0xbb, 0xbf]); // the BOM: Excel then reads UTF-8
    expect(new TextDecoder().decode(bytes)).toBe('tag_no,category,purity,gross_wt\r\n');
    const lines = (await downloads[1].blob.text()).split('\r\n');
    expect(lines[2]).toBe(`"7","remarks","'=HYPERLINK(""http://x"")","Say ""why"""`);
    expect(lines[3]).toBe('"","","","The whole file"');
  });

  it.each([['=1+1', `"'=1+1"`], ['+91', `"'+91"`], ['-5', `"'-5"`], ['@SUM(A1)', `"'@SUM(A1)"`], ['\tx', `"'\tx"`], [-5, '"-5"'], ['a=b', '"a=b"'], [null, '""']])(
    'csvCell(%j) = %s', (value, cell) => expect(csvCell(value)).toBe(cell));
});

describe('ImportList', () => {
  it('lists past imports, and opens the pieces of one', async () => {
    api.list.mockResolvedValue({ rows: [{ id: 3, fileName: 'જૂનો.csv', pieces: 4320, createdAt: '2026-12-24T14:32:00Z', createdBy: 'Meena' }], total: 1 });
    const f = TestBed.createComponent(ImportList);
    await settle(f);
    expect(f.componentInstance.rows()[0]).toMatchObject({ at: '24/12/2026 20:02', fileName: 'જૂનો.csv' });
    expect(field(f, 'wrongFile')).toBe('IMPORT_WRONG_FILE');
    f.componentInstance.open({ id: 3 });
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledWith(['/stock/imports', 3]);
  });

  it('shows a piece that moved away without a way to open it', async () => {
    const piece: ImportPiece = { tagId: 9, tagNo: 'A1', categoryName: 'Ring', purityCode: '22K', grossWt: 5, netWt: 5, fineWt: 4.58, status: 'SOLD' };
    api.pieces.mockResolvedValue({ rows: [piece, { ...piece, tagNo: 'A2', tagId: null, status: 'OTHER_BRANCH' }], total: 2 });
    const f = TestBed.createComponent(ImportList);
    f.componentRef.setInput('id', '3');
    await settle(f);
    expect(api.pieces).toHaveBeenCalledExactlyOnceWith(3, expect.anything());
    expect(f.componentInstance.rows().map((r) => r['statusText'])).toEqual(['TAG_STATUS_SOLD', 'IMPORT_STATUS_OTHER_BRANCH']);
    f.componentInstance.open(f.componentInstance.rows()[1]);
    expect(TestBed.inject(Router).navigate).not.toHaveBeenCalled();
    f.componentInstance.open(f.componentInstance.rows()[0]);
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledWith(['/stock/tag', 9]);
  });
});
