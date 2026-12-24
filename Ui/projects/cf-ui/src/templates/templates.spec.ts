import { Component, inject, Injectable, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { CfDataSource, EntityDef, GridQuery, resolveFieldState, SaveObj, SaveOutcome } from '@cf/ui/core';
import { provideCfBuiltIns } from '@cf/ui/editors';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  CF_DRAFT_SCOPE,
  CF_SCREEN_ACCESS,
  CfScreenAccess,
  capEntityAccess,
  CfConfirm,
  CfReportRejected,
  CfReportResult,
  CfReportSource,
  CfScreenHost,
  CfTemplateRegistry,
  cfUnsavedChangesGuard,
  CfMasterCommand,
  CfMasterCommandContext,
  provideCfDataSources,
  provideCfMasterCommands,
  provideCfEntities,
  provideCfReportSources,
  provideCfScreens,
} from './index';

type Row = Record<string, unknown>;

// ------------------------------------------------------------------ fixtures (plain JSON, as from a file)

const ITEM: EntityDef = {
  name: 'item',
  rowKey: 'id',
  rowVersion: 'rowVersion',
  fields: [
    { name: 'id', label: 'ID', type: 'number', key: 'auto' },
    { name: 'code', label: 'CODE', type: 'text', required: true, key: 'primary', serverName: 'item_code' },
    { name: 'name', label: 'NAME', type: 'text', required: true },
    { name: 'secretNote', label: 'NOTE', type: 'text', secret: true },
    { name: 'rowVersion', label: 'VER', type: 'number', access: 'hidden' },
  ],
};
const FILTER: EntityDef = {
  name: 'itemFilter',
  rowKey: 'text',
  fields: [{ name: 'text', label: 'TEXT', type: 'text', defaults: { add: 'ri' } }],
};
const MASTER = {
  kind: 'master', id: 'item', title: 'ITEMS', entity: 'item', dataSource: 'items',
  list: { columns: [{ field: 'code' }, { field: 'name' }], pageSizes: [10], defaultSort: [{ field: 'code', dir: 'asc' }] },
  form: { sections: [{ fields: ['code', 'name', 'secretNote'] }] },
};
const RATES = { ...MASTER, id: 'rates', addOnly: true };
const WITH_COMMAND = { ...MASTER, id: 'cmd', commands: [{ id: 'rename', label: 'RENAME', command: 'item.rename', shortcut: 'Alt+R' }] };
const REPORT = {
  kind: 'report', id: 'history', title: 'HISTORY', filterEntity: 'itemFilter', filters: { sections: [{ fields: ['text'] }] },
  entity: 'item', columns: [{ field: 'code' }, { field: 'id', summary: 'count' }], dataSource: 'history', pageSizes: [2],
};

/** Stand-in for the app's API class. The server owns ids and row versions (like the audit trigger, D4). */
@Injectable()
class FakeItems implements CfDataSource<Row> {
  readonly db = new Map<number, Row>([[1, { id: 1, code: 'RING', name: 'Ring', rowVersion: 1 }]]);
  readonly queries: GridQuery[] = [];
  readonly saves: SaveObj<Row>[] = [];
  nextOutcome: SaveOutcome | null = null;
  /** Set before setup(): the server refuses the list (e.g. 403, the role may not see these records). */
  static refuseList = false;
  private nextId = 2;

  async list(query: GridQuery) {
    this.queries.push(query);
    if (FakeItems.refuseList) throw new Error('refused');
    return { rows: [...this.db.values()].map((r) => ({ ...r })), total: this.db.size };
  }
  async get(key: unknown) {
    return { ...this.db.get(Number(key))! };
  }
  describeError(error: unknown) {
    return error instanceof Error && error.message === 'refused' ? 'Your role does not allow this.' : null;
  }
  async save(changes: SaveObj<Row>): Promise<SaveOutcome> {
    this.saves.push(structuredClone(changes));
    if (this.nextOutcome) return this.nextOutcome;
    const rowVersions: Record<string, number> = {};
    for (const row of changes.update) {
      const stored = this.db.get(Number(row['id']))!;
      if (stored['rowVersion'] !== row['rowVersion']) return { ok: false, messages: [{ code: 'CONFLICT', text: 'Changed by someone else' }] };
      this.db.set(Number(row['id']), { ...row, code: String(row['code']).toUpperCase(), rowVersion: Number(row['rowVersion']) + 1 });
    }
    const insertedKeys = changes.add.map((row) => {
      const id = this.nextId++;
      this.db.set(id, { ...row, id, code: String(row['code']).toUpperCase(), rowVersion: 1 });
      return id;
    });
    return { ok: true, messages: [], insertedKeys, rowVersions };
  }
}

@Injectable()
class FakeHistory implements CfReportSource {
  readonly calls: { filters: Row; query: GridQuery }[] = [];
  nextRejection: CfReportRejected | null = null;
  async run(filters: Row, query: GridQuery): Promise<CfReportResult | CfReportRejected> {
    this.calls.push({ filters: { ...filters }, query });
    if (this.nextRejection) return this.nextRejection;
    return { rows: [{ id: 1, code: 'RING' }, { id: 2, code: 'CHAIN' }], total: 3, totals: { id: 3 } };
  }
}

/** Stand-in for an app command (e.g. "reset password"): changes the stored record and asks for a reload. */
@Injectable()
class FakeRename implements CfMasterCommand {
  // Lazy classes are not in the root injector, so one can't inject another: ask the registry, when needed
  // (the data source and the command load in parallel). An app shares state through a root service instead.
  private readonly templates = inject(CfTemplateRegistry);
  private get items() {
    return this.templates.dataSource('items') as FakeItems;
  }
  readonly calls: CfMasterCommandContext[] = [];
  async run(context: CfMasterCommandContext) {
    this.calls.push(context);
    const stored = this.items.db.get(Number(context.recordKey))!;
    this.items.db.set(Number(context.recordKey), { ...stored, name: 'Renamed', rowVersion: Number(stored['rowVersion']) + 1 });
    return { reload: true };
  }
}

@Component({ imports: [CfScreenHost], template: `<cf-screen-host [screenId]="id()" />` })
class Host {
  readonly id = signal('item');
}

// ------------------------------------------------------------------ helpers

let fixture: ComponentFixture<Host>;
let confirmAnswer = true;
const confirm = { discardChanges: vi.fn(async () => confirmAnswer) };

function setup(screen: string, scope: string | null = 'ACME:u1', access?: (id: string) => CfScreenAccess) {
  TestBed.configureTestingModule({
    providers: [
      provideCfBuiltIns(),
      provideCfEntities({ item: () => ITEM, itemFilter: async () => ({ default: FILTER }) }),
      provideCfScreens({
        item: async () => ({ default: MASTER }), rates: () => RATES, history: () => REPORT, cmd: () => WITH_COMMAND,
        broken: () => ({ ...MASTER, id: 'broken', list: { columns: [{ field: 'nmae' }] } }),
      }),
      provideCfDataSources({ items: async () => FakeItems }),
      provideCfReportSources({ history: async () => FakeHistory }),
      provideCfMasterCommands({ 'item.rename': async () => FakeRename }),
      { provide: CF_DRAFT_SCOPE, useValue: () => scope },
      { provide: CfConfirm, useValue: confirm },
      ...(access ? [{ provide: CF_SCREEN_ACCESS, useValue: access }] : []),
    ],
  });
  fixture = TestBed.createComponent(Host);
  fixture.componentInstance.id.set(screen);
}

const el = () => fixture.nativeElement as HTMLElement;
const settle = async () => {
  for (let i = 0; i < 4; i++) {
    await fixture.whenStable();
    await new Promise((r) => setTimeout(r));
  }
};
// Lazy classes live in the registry (one instance per app), not in the root injector.
const templates = () => TestBed.inject(CfTemplateRegistry);
const items = () => templates().dataSource('items') as FakeItems;
const run = async (id: string) => {
  await TestBed.inject(ScreenActionRegistry).run(id);
  await settle();
};
const input = (field: string) => el().querySelector<HTMLInputElement>(`cf-form [data-cf-field="${field}"] [data-cf-input]`)!;
async function type(field: string, text: string) {
  const i = input(field);
  i.focus();
  i.value = text;
  i.dispatchEvent(new Event('input', { bubbles: true }));
  await settle();
}
const mode = () => el().querySelector('[data-cf-field="mode"]')?.textContent?.trim();
const host = () => fixture.debugElement.children[0].componentInstance as CfScreenHost;

beforeEach(() => {
  localStorage.clear();
  FakeItems.refuseList = false;
  confirmAnswer = true;
  confirm.discardChanges.mockClear();
});
afterEach(() => localStorage.clear());

// ------------------------------------------------------------------ master

describe('cf-master-screen (through cf-screen-host)', () => {
  it('loads the list with the config defaults and starts in Add', async () => {
    setup('item');
    await settle();
    expect(items().queries[0]).toEqual({ sort: [{ field: 'code', dir: 'asc' }], filters: {}, match: 'all', page: { index: 0, size: 10 } });
    expect(el().querySelector('tbody')?.textContent).toContain('RING');
    expect(mode()).toBe('CF_MODE_ADD');
    expect(el().querySelector('[data-cf-action="edit"]')).not.toBeNull();
  });

  it('Save sends ONE add, then reloads the record the server stored (Save & Stay → Edit)', async () => {
    setup('item');
    await settle();
    await type('code', 'chain');
    await type('name', 'Chain');
    await run('save');

    expect(items().saves[0].add).toEqual([expect.objectContaining({ code: 'chain', name: 'Chain' })]);
    expect(items().saves[0].update).toEqual([]);
    expect(mode()).toBe('CF_MODE_EDIT');
    expect(input('code').value).toBe('CHAIN'); // what the server normalised, not what was typed
    expect(items().queries.length).toBe(2); // list refreshed
  });

  it('an Edit save sends the loaded rowVersion back unchanged; Save & New goes to Add', async () => {
    setup('item');
    await settle();
    el().querySelector('tbody td[data-cf-field="name"]')!.dispatchEvent(new MouseEvent('dblclick', { bubbles: true }));
    await settle();
    expect(mode()).toBe('CF_MODE_EDIT');
    await type('name', 'Gold ring');
    await run('saveNew');
    expect(items().saves[0].update).toEqual([expect.objectContaining({ id: 1, name: 'Gold ring', rowVersion: 1 })]);
    expect(items().db.get(1)!['rowVersion']).toBe(2);
    expect(mode()).toBe('CF_MODE_ADD');
  });

  it('shows an INLINE server error under its field (matched by serverName) and others in the summary', async () => {
    setup('item');
    await settle();
    items().nextOutcome = { ok: false, messages: [
      { code: 'CODE_TAKEN', text: 'Code already used', field: 'item_code', displayType: 'INLINE' },
      { code: 'X', text: 'Not saved', displayType: 'BANNER' },
    ] };
    await type('code', 'ring');
    await type('name', 'Ring 2');
    await run('save');
    expect(el().querySelector('cf-form [data-cf-field="code"]')?.textContent).toContain('Code already used');
    expect(el().querySelector('cf-error-summary')?.textContent).toContain('Not saved');
    expect(mode()).toBe('CF_MODE_ADD');
  });

  it('does not save an invalid form', async () => {
    setup('item');
    await settle();
    await run('save');
    expect(items().saves).toEqual([]);
    expect(el().querySelector('cf-error-summary')).not.toBeNull();
  });

  it('asks before throwing away unsaved work (switching record, New, the route guard)', async () => {
    setup('item');
    await settle();
    await type('name', 'half typed');
    expect(host().hasUnsavedChanges()).toBe(true);

    confirmAnswer = false;
    await run('new');
    expect(confirm.discardChanges).toHaveBeenCalledOnce();
    expect(input('name').value).toBe('half typed');
    const guard = TestBed.runInInjectionContext(() => cfUnsavedChangesGuard(host()));
    expect(await guard).toBe(false);

    confirmAnswer = true;
    el().querySelector('tbody td[data-cf-field="name"]')!.dispatchEvent(new MouseEvent('dblclick', { bubbles: true }));
    await settle();
    expect(input('name').value).toBe('Ring');
    expect(host().hasUnsavedChanges()).toBe(false);
    expect(TestBed.runInInjectionContext(() => cfUnsavedChangesGuard(host()))).toBe(true);
  });

  it('keeps a scoped browser draft without secret fields, and offers it on the next visit', async () => {
    setup('item');
    await settle();
    await type('name', 'Bangle');
    await type('secretNote', 'cost 4200');
    await new Promise((r) => setTimeout(r, 1100)); // autosave is debounced by 1 s
    const stored = JSON.parse(localStorage.getItem('cf.draft.ACME:u1.item.new')!);
    expect(stored.values.name).toBe('Bangle');
    expect(stored.values).not.toHaveProperty('secretNote');

    fixture.destroy();
    TestBed.resetTestingModule();
    setup('item');
    await settle();
    expect(el().querySelector('cf-banner')?.textContent).toContain('CF_DRAFT_FOUND');
    el().querySelector<HTMLButtonElement>('[data-cf-action="restoreDraft"]')!.click();
    await settle();
    expect(input('name').value).toBe('Bangle');
  });

  it('writes no draft when no user scope is known', async () => {
    setup('item', null);
    await settle();
    await type('name', 'Bangle');
    await new Promise((r) => setTimeout(r, 1100));
    expect(localStorage.length).toBe(0);
  });

  it('a refused list says why in a banner of its own, not in the "fix these before saving" summary', async () => {
    FakeItems.refuseList = true;
    setup('item', 'ACME:u1', () => ({ actions: [] }));
    await settle();
    const banner = el().querySelector('[data-cf-field="loadError"]');
    expect(banner?.textContent).toContain('Your role does not allow this.');
    expect(el().querySelector('cf-error-summary')).toBeNull();
  });

  it('a list that fails for no stated reason: the general load text, also in its own banner', async () => {
    setup('item');
    await settle();
    vi.spyOn(items(), 'list').mockRejectedValueOnce(new Error('offline'));
    el().querySelector<HTMLElement>('cf-grid th[data-cf-field="name"]')!.click(); // a sort reloads the list
    await settle();
    expect(el().querySelector('[data-cf-field="loadError"]')?.textContent).toContain('CF_LOAD_FAILED');
    expect(el().querySelector('cf-error-summary')).toBeNull();
  });

  it('addOnly: saved rows open read-only and Edit / Copy are not offered', async () => {
    setup('rates');
    await settle();
    expect(el().querySelector('[data-cf-action="edit"]')).toBeNull();
    expect(el().querySelector('[data-cf-action="copy"]')).toBeNull();
    el().querySelector('tbody td[data-cf-field="name"]')!.dispatchEvent(new MouseEvent('dblclick', { bubbles: true }));
    await settle();
    expect(mode()).toBe('CF_MODE_DETAIL');
    expect(await TestBed.inject(ScreenActionRegistry).run('edit')).toEqual({ ok: false, reason: 'disabled' });
  });
});

// ------------------------------------------------------------------ app access policy (CF_SCREEN_ACCESS)

describe('cf-master-screen with CF_SCREEN_ACCESS', () => {
  const readonly = (field: string) =>
    el().querySelector(`cf-form [data-cf-field="${field}"]`)!.classList.contains('cf-field--readonly');

  it('narrows the actions (toolbar AND shortcuts) and caps a field at read', async () => {
    setup('item', 'ACME:u1', (id) => (id === 'item' ? { actions: ['new', 'save', 'cancel'], fields: { name: 'read' } } : {}));
    await settle();

    expect(el().querySelector('[data-cf-action="copy"]')).toBeNull();
    expect(el().querySelector('[data-cf-action="save"]')).not.toBeNull();
    expect(await TestBed.inject(ScreenActionRegistry).run('copy')).toEqual({ ok: false, reason: 'disabled' });
    expect(readonly('name')).toBe(true);
    expect(readonly('code')).toBe(false);
  });

  it('without save, every field is read-only', async () => {
    setup('item', 'ACME:u1', () => ({ actions: [] }));
    await settle();

    expect(el().querySelector('[data-cf-action="save"]')).toBeNull();
    expect(el().querySelector('[data-cf-action="new"]')).toBeNull();
    expect(['code', 'name', 'secretNote'].map(readonly)).toEqual([true, true, true]);
  });
});

// ------------------------------------------------------------------ where the cursor starts

describe('cf-master-screen: the cursor when the screen opens', () => {
  const activeField = () => document.activeElement?.closest('[data-cf-field]')?.getAttribute('data-cf-field') ?? null;
  const inList = () => !!document.activeElement?.closest('cf-grid tbody');

  beforeEach(() => (document.activeElement as HTMLElement | null)?.blur());

  it('a user who may edit starts in the form, once its lazy editors have loaded', async () => {
    setup('item');
    await settle();
    expect(activeField()).toBe('code');
    expect(document.activeElement?.closest('cf-form')).not.toBeNull();
  });

  it('a user who may not edit starts on the first list row, after the FIRST load only', async () => {
    setup('item', 'ACME:u1', () => ({ actions: [] }));
    await settle();
    expect(inList()).toBe(true);

    // A sort reloads the list: the cursor is not pulled back, even with nothing focused.
    el().querySelector<HTMLElement>('cf-grid th[data-cf-field="name"]')!.click();
    (document.activeElement as HTMLElement | null)?.blur();
    await settle();
    expect(items().queries.length).toBe(2);
    expect(document.activeElement).toBe(document.body);
  });

  it('addOnly: after Save the next new record is open with the cursor on its first field', async () => {
    setup('rates');
    await settle();
    await type('code', 'k22');
    await type('name', '22 carat');
    (document.activeElement as HTMLElement | null)?.blur();
    await run('save');

    expect(items().saves.length).toBe(1);
    expect(mode()).toBe('CF_MODE_ADD'); // a saved rate can't be edited, so the next one starts
    expect(input('code').value).toBe('');
    expect(activeField()).toBe('code');
  });
});

// ------------------------------------------------------------------ config.commands (provideCfMasterCommands)

describe('cf-master-screen commands', () => {
  const button = () => el().querySelector<HTMLButtonElement>('[data-cf-action="rename"]');
  const openRing = async () => {
    el().querySelector('tbody td[data-cf-field="name"]')!.dispatchEvent(new MouseEvent('dblclick', { bubbles: true }));
    await settle();
  };

  it('acts only on an open, saved record without unsaved edits', async () => {
    setup('cmd');
    await settle();
    expect(button()?.disabled).toBe(true); // Add: nothing stored to act on
    expect(await TestBed.inject(ScreenActionRegistry).run('rename')).toEqual({ ok: false, reason: 'disabled' });

    await openRing();
    expect(button()?.disabled).toBe(false);
    await type('name', 'Half typed');
    expect(button()?.disabled).toBe(true); // save or cancel first
  });

  it('gets the stored record, and reload shows what the server holds now', async () => {
    setup('cmd');
    await settle();
    await openRing();
    const queriesBefore = items().queries.length;
    await run('rename');

    const command = templates().command('item.rename') as FakeRename;
    expect(command.calls).toEqual([{ screenId: 'cmd', recordKey: 1, record: expect.objectContaining({ id: 1, code: 'RING', rowVersion: 1 }) }]);
    expect(input('name').value).toBe('Renamed');
    expect(items().queries.length).toBe(queriesBefore + 1);
  });

  it('CF_SCREEN_ACCESS can hide a command (button and shortcut)', async () => {
    setup('cmd', 'ACME:u1', () => ({ commands: [] }));
    await settle();
    await openRing();
    expect(button()).toBeNull();
    expect(await TestBed.inject(ScreenActionRegistry).run('rename')).toEqual({ ok: false, reason: 'unknownAction' });
  });
});

describe('capEntityAccess', () => {
  it('folds caps into mode caps, so a rule cannot lift them, and leaves other fields alone', () => {
    const entity: EntityDef = {
      name: 't', rowKey: 'id',
      fields: [
        { name: 'id', label: 'ID', type: 'number', key: 'auto' },
        { name: 'limit', label: 'L', type: 'number', modes: { Edit: 'hidden' },
          rules: [{ when: { field: 'id', in: [5] }, then: { access: 'edit' } }] },
      ],
    };

    const capped = capEntityAccess(entity, { limit: 'read' }, false);
    expect(capped.fields[0]).toBe(entity.fields[0]);
    expect(capped.fields[1].modes).toEqual({ Add: 'read', Edit: 'hidden', Copy: 'read', Detail: 'read' });
    expect(resolveFieldState(capped.fields[1], 'Add', { id: 5 }).access).toBe('read'); // the rule says edit
    expect(capEntityAccess(entity, undefined, false)).toBe(entity);
    expect(capEntityAccess(entity, undefined, true).fields.every((f) => f.modes?.Add === 'read')).toBe(true);
  });
});

// ------------------------------------------------------------------ host + report

describe('cf-screen-host', () => {
  it('shows every config error instead of a broken screen', async () => {
    setup('broken');
    await settle();
    const banner = el().querySelector('cf-banner')!;
    expect(banner.textContent).toContain('list.columns[0].field: "nmae" is not a field of item');
    expect(el().querySelector('cf-master-screen')).toBeNull();
  });

  it('reports an unknown screen id', async () => {
    setup('nope');
    await settle();
    expect(el().querySelector('cf-banner')?.textContent).toContain('screen "nope" is not registered');
  });
});

describe('cf-report-screen', () => {
  it('runs with the filter defaults, shows server totals, and pages with the SAME filters', async () => {
    setup('history');
    await settle();
    const history = templates().reportSource('history') as FakeHistory;
    expect(history.calls).toEqual([]); // no autoRun

    await type('text', 'ring');
    await run('run');
    expect(history.calls[0]).toMatchObject({ filters: { text: 'ring' }, query: { page: { index: 0, size: 2 } } });
    expect(el().querySelector('tfoot, tr.mat-mdc-footer-row')?.textContent).toContain('3');

    await type('text', 'half edited, not run');
    el().querySelector<HTMLButtonElement>('button[aria-label*="Next"], .mat-mdc-paginator-navigation-next')?.click();
    await settle();
    expect(history.calls.at(-1)).toMatchObject({ filters: { text: 'ring' }, query: { page: { index: 1 } } });
  });

  it('a rejected run puts INLINE messages under the filter field and the rest in the summary', async () => {
    setup('history');
    await settle();
    (templates().reportSource('history') as FakeHistory).nextRejection = {
      ok: false,
      messages: [
        { code: 'DATE_RANGE_TOO_LONG', text: 'At most 366 days.', field: 'text', displayType: 'INLINE' },
        { code: 'OTHER', text: 'Something else.', displayType: 'TOAST' },
      ],
    };
    await run('run');
    expect(el().querySelector('cf-form [data-cf-field="text"]')?.textContent).toContain('At most 366 days.');
    expect(el().querySelector('cf-error-summary')?.textContent).toContain('Something else.');
    expect(el().querySelector('cf-error-summary')?.textContent).not.toContain('At most 366 days.');
    expect(el().querySelectorAll('cf-grid tr[mat-row]').length).toBe(0);
  });
});
