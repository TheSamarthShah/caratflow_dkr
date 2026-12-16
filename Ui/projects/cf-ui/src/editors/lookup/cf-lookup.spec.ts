import { Component, computed, signal, WritableSignal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import {
  CfFieldContext,
  CfLookupQuery,
  CfLookupSource,
  FieldDef,
  FieldState,
  provideCfLookupSource,
  createEditorHooks,
  ValidationError,
  WriteResult,
} from '@cf/ui/core';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CfLookup, highlightParts } from './cf-lookup';

type Row = Record<string, unknown>;

const PARTIES: Row[] = [
  { id: 1, code: 'P001', name: 'Shree Ambica Jewellers', phone: '9825000001', stateCode: '24' },
  { id: 2, code: 'P002', name: 'Shree Krishna Gold', phone: '9825000002', stateCode: '24' },
  { id: 3, code: 'P003', name: 'Mahalaxmi Gold House', phone: '9820000003', stateCode: '27' },
];

/** Fake app source: exact = code or phone; otherwise "name contains". Records every call. */
const calls: CfLookupQuery[] = [];
const source: CfLookupSource = {
  search: vi.fn(async (_id: string, q: CfLookupQuery) => {
    calls.push(q);
    const t = q.text.toLowerCase();
    const rows = q.exact
      ? PARTIES.filter((p) => p['code'] === q.text || p['phone'] === q.text)
      : PARTIES.filter((p) => String(p['name']).toLowerCase().includes(t));
    return { rows: rows.slice(0, q.page.size), total: rows.length, columns: [] };
  }),
  resolve: vi.fn(async (_id: string, values: unknown[]) => PARTIES.filter((p) => values.includes(p['id']))),
};

const partyDef: FieldDef = {
  name: 'partyId',
  label: 'PARTY',
  type: 'lookup',
  storage: 'number',
  required: true,
  lookup: { id: 'party', valueField: 'id', displayField: 'name', codeField: 'code', map: { partyName: 'name', stateCode: 'stateCode' } },
};

const EDITABLE: FieldState = { access: 'edit', visible: true, editable: true, required: true, reason: null };

/** A CfFieldContext without cf-form: cf-lookup works on its own (e.g. a toolbar search box). */
function makeCtx(def: FieldDef, row: WritableSignal<Row>) {
  const editorError = signal<ValidationError | null>(null);
  const touched = signal(false);
  const write = (patch: Readonly<Row>): WriteResult => {
    row.update((r) => ({ ...r, ...patch }));
    return { ok: true, changed: Object.keys(patch), rejected: [] };
  };
  const ctx = {
    variant: 'form',
    cancel: vi.fn(),
    def,
    value: computed(() => row()[def.name]),
    state: signal(EDITABLE),
    error: computed(() => (touched() ? (editorError()?.code ?? null) : null)),
    source: signal(null),
    row,
    set: vi.fn((value: unknown) => write({ [def.name]: value })),
    setMany: vi.fn((patch: Readonly<Row>) => write(patch)),
    setError: vi.fn((e: ValidationError | null) => editorError.set(e)),
    labelOf: (field: string) => field.toUpperCase(),
    touch: () => touched.set(true),
    next: vi.fn(),
    ...createEditorHooks(),
  } satisfies CfFieldContext;
  return ctx;
}

@Component({
  imports: [CfLookup],
  template: `<cf-lookup [ctx]="ctx()" />`,
})
class Host {
  readonly row = signal<Row>({ partyId: null, partyName: null, stateCode: null });
  readonly ctx = signal(makeCtx(partyDef, this.row));
}

describe('cf-lookup', () => {
  let fixture: ComponentFixture<Host>;
  let host: Host;

  const input = () => (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>('input')!;
  const options = () => [...document.querySelectorAll<HTMLElement>('.cf-lookup__list [role=option].cf-menu__item')];
  const settle = () => fixture.whenStable(); // also waits for the debounce + search (PendingTasks)

  async function type(text: string): Promise<void> {
    input().focus();
    input().value = text;
    input().dispatchEvent(new Event('input', { bubbles: true }));
    await fixture.whenStable();
  }

  async function press(key: string, init: KeyboardEventInit = {}, target: Element = input()): Promise<KeyboardEvent> {
    const e = new KeyboardEvent('keydown', { key, code: key, bubbles: true, cancelable: true, ...init });
    target.dispatchEvent(e);
    await settle();
    return e;
  }

  beforeEach(async () => {
    calls.length = 0;
    vi.mocked(source.search).mockClear();
    vi.mocked(source.resolve).mockClear();
    TestBed.configureTestingModule({
      providers: [
        provideCfLookupSource(() => source),
        // jsdom fires no animationend: let MatDialog open/close instantly.
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
      ],
    });
    fixture = TestBed.createComponent(Host);
    host = fixture.componentInstance;
    await settle();
  });

  it('exact code + Enter resolves directly: no list, ONE setMany with value + mapped fields, then moves on', async () => {
    input().focus();
    input().value = 'P003';
    input().dispatchEvent(new Event('input', { bubbles: true }));
    fixture.detectChanges(); // render, but don't wait for the debounce (a real keypress comes after a render too)
    expect(host.ctx().pending()).not.toBe(''); // hosts leave this Enter to us
    await press('Enter'); // before the type-ahead debounce fires

    expect(host.ctx().setMany).toHaveBeenCalledTimes(1);
    expect(host.ctx().setMany).toHaveBeenCalledWith({ partyId: 3, partyName: 'Mahalaxmi Gold House', stateCode: '27' }, 'lookup');
    expect(host.ctx().next).toHaveBeenCalledWith(1);
    expect(calls).toEqual([expect.objectContaining({ text: 'P003', exact: true })]); // the debounced search was cancelled
    expect(options()).toHaveLength(0);
    expect(input().value).toBe('Mahalaxmi Gold House');
    expect(host.ctx().pending()).toBe(''); // resolved: Enter belongs to the host again
  });

  it('type-ahead: debounced search, ↓ + Enter picks, one setMany', async () => {
    await type('shree');
    expect(calls).toEqual([expect.objectContaining({ text: 'shree', exact: false, page: { index: 0, size: 10 } })]);
    expect(options().map((o) => o.textContent?.trim())).toEqual([
      expect.stringContaining('Shree Ambica'),
      expect.stringContaining('Shree Krishna'),
    ]);
    expect(input().getAttribute('aria-expanded')).toBe('true');

    await press('ArrowDown');
    expect(input().getAttribute('aria-activedescendant')).toBe(options()[1].id);
    await press('Enter');

    expect(host.ctx().setMany).toHaveBeenCalledTimes(1);
    expect(host.row()).toMatchObject({ partyId: 2, partyName: 'Shree Krishna Gold', stateCode: '24' });
    expect(options()).toHaveLength(0);
  });

  it('a fast typist sends one search, not one per key', async () => {
    input().focus();
    for (const text of ['s', 'sh', 'shr', 'shre']) {
      input().value = text;
      input().dispatchEvent(new Event('input', { bubbles: true }));
    }
    await settle();
    expect(calls.map((c) => c.text)).toEqual(['shre']);
  });

  it('editing the text after a pick clears the value AND every mapped field (no stale party id)', async () => {
    host.row.set({ partyId: 1, partyName: 'Shree Ambica Jewellers', stateCode: '24' });
    await settle();
    expect(input().value).toBe('Shree Ambica Jewellers');

    await type('Shree Ambica Jewellerz');
    expect(host.ctx().setMany).toHaveBeenCalledWith({ partyId: null, partyName: null, stateCode: null }, 'lookup');
    expect(host.row()).toEqual({ partyId: null, partyName: null, stateCode: null });
    expect(input().value).toBe('Shree Ambica Jewellerz'); // the typing itself is kept
  });

  it('unresolved text on blur → LOOKUP_NOT_FOUND; editing clears it', async () => {
    await type('zzz');
    input().blur();
    await settle();
    expect(host.ctx().setError).toHaveBeenLastCalledWith({ code: 'LOOKUP_NOT_FOUND', params: { text: 'zzz' } });
    // Standalone, the error LINE is the host's job (cf-form draws it); the input still reports it.
    expect(input().getAttribute('aria-invalid')).toBe('true');

    await type('Maha');
    expect(host.ctx().setError).toHaveBeenLastCalledWith(null);
  });

  it('Enter on text that matches nothing reports LOOKUP_NOT_FOUND and stays', async () => {
    input().focus();
    input().value = 'nobody';
    input().dispatchEvent(new Event('input', { bubbles: true }));
    await press('Enter');
    expect(host.ctx().setError).toHaveBeenLastCalledWith({ code: 'LOOKUP_NOT_FOUND', params: { text: 'nobody' } });
    expect(host.ctx().next).not.toHaveBeenCalled();
    expect(host.ctx().setMany).not.toHaveBeenCalled();
  });

  it('a missing dependent param blocks the search and says what to fill first', async () => {
    host.ctx.set(makeCtx({ ...partyDef, lookup: { ...partyDef.lookup!, params: { state: 'stateCode' } } }, host.row));
    await settle();
    await type('shree');
    expect(source.search).not.toHaveBeenCalled();
    expect((fixture.nativeElement as HTMLElement).querySelector('.cf-lookup__blocked')?.textContent?.trim()).toBe('CF_LOOKUP_NEEDS');

    host.row.update((r) => ({ ...r, stateCode: '24' }));
    await type('shre');
    expect(calls).toEqual([expect.objectContaining({ text: 'shre', params: { state: '24' } })]);
  });

  it('F2 opens the full dialog; Enter there picks with ONE setMany and moves on', async () => {
    input().focus();
    const e = await press('F2');
    expect(e.defaultPrevented).toBe(true);
    const dialogInput = document.querySelector<HTMLInputElement>('cf-lookup-dialog input')!;
    expect(dialogInput).toBeTruthy();
    expect(document.querySelectorAll('cf-lookup-dialog tr.mat-mdc-row')).toHaveLength(3);

    await press('ArrowDown', {}, dialogInput);
    await press('Enter', {}, dialogInput);
    await settle();
    expect(document.querySelector('cf-lookup-dialog')).toBeNull();
    expect(host.ctx().setMany).toHaveBeenCalledTimes(1);
    expect(host.row()).toMatchObject({ partyId: 2, stateCode: '24' });
    expect(host.ctx().next).toHaveBeenCalledWith(1);
  });

  it('shows the display text of a stored id, asking the source only when no mapped field holds it', async () => {
    host.ctx.set(makeCtx({ ...partyDef, lookup: { ...partyDef.lookup!, map: {} } }, host.row));
    host.row.set({ partyId: 3 });
    await settle();
    expect(source.resolve).toHaveBeenCalledTimes(1);
    expect(input().value).toBe('Mahalaxmi Gold House');
  });
});

describe('highlightParts', () => {
  it('splits around every case-insensitive match, keeping the original case', () => {
    expect(highlightParts('Shree Ambica Shree', 'shree')).toEqual([
      { text: 'Shree', match: true },
      { text: ' Ambica ', match: false },
      { text: 'Shree', match: true },
    ]);
  });

  it('treats typed symbols literally and handles no query or no match', () => {
    expect(highlightParts('A (B) C', '(b)')).toEqual([
      { text: 'A ', match: false },
      { text: '(B)', match: true },
      { text: ' C', match: false },
    ]);
    expect(highlightParts('Gold', '')).toEqual([{ text: 'Gold', match: false }]);
    expect(highlightParts('Gold', 'x')).toEqual([{ text: 'Gold', match: false }]);
  });
});
