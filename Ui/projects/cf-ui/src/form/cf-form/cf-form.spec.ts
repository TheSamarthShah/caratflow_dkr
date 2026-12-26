import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, signal, viewChild } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { CfLookupSource, EntityDef, FieldMessage, FormLayout, Mode, provideCfLookupSource } from '@cf/ui/core';
import { provideCfBuiltIns } from '@cf/ui/editors';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CfForm } from './cf-form';

const entity: EntityDef = {
  name: 'item',
  rowKey: 'id',
  rowVersion: 'rowVersion',
  fields: [
    { name: 'id', label: 'ID', type: 'number', key: 'auto', access: 'hidden' },
    { name: 'tagNo', label: 'TAG_NO', type: 'text', key: 'primary', required: true },
    // The lookup field stores the id; the same pick writes partyName, which Detail mode shows.
    {
      name: 'partyId', label: 'PARTY', type: 'lookup', storage: 'number', required: true,
      lookup: { id: 'party', valueField: 'id', displayField: 'name', codeField: 'code', map: { partyName: 'name' } },
    },
    { name: 'partyName', label: 'PARTY_NAME', type: 'text', access: 'hidden' },
    { name: 'grossWt', label: 'GROSS_WT', type: 'number', required: true, scale: 3, serverName: 'gross_wt' },
    { name: 'stoneWt', label: 'STONE_WT', type: 'number', scale: 3 },
    { name: 'netWt', label: 'NET_WT', type: 'number', scale: 3, access: 'read', formula: 'grossWt - stoneWt' },
    { name: 'purity', label: 'PURITY', type: 'select', options: [{ code: 91.6, label: '22K' }, { code: 75, label: '18K' }] },
    { name: 'remarks', label: 'REMARKS', type: 'textarea' },
    { name: 'rowVersion', label: 'VER', type: 'number', access: 'hidden' },
  ],
};

const layout: FormLayout = {
  sections: [
    { title: 'MAIN', fields: ['tagNo', 'partyId', 'grossWt', 'stoneWt'] },
    { fields: ['netWt', 'purity', { name: 'remarks', span: 3 }] },
  ],
};

const record = {
  id: 9, tagNo: 'T-100', partyId: 3, partyName: 'Acme', grossWt: 10.255, stoneWt: 0.25, netWt: 10.005,
  purity: 91.6, remarks: 'rush', rowVersion: 2,
};

@Component({
  imports: [CfForm],
  template: `<cf-form
    [entity]="entity"
    [layout]="layout"
    [mode]="mode()"
    [(value)]="value"
    [initial]="initial()"
    [messages]="messages()"
    (exitEnd)="exits.push('end')"
    (exitStart)="exits.push('start')"
  />`,
})
class Host {
  readonly entity = entity;
  readonly layout = layout;
  readonly mode = signal<Mode>('Add');
  readonly value = signal<Record<string, unknown>>({});
  readonly initial = signal<Record<string, unknown>>({});
  readonly messages = signal<FieldMessage[]>([]);
  readonly exits: string[] = [];
  readonly form = viewChild.required(CfForm);
}

describe('cf-form', () => {
  let fixture: ComponentFixture<Host>;
  let host: Host;

  const el = () => fixture.nativeElement as HTMLElement;
  const field = (name: string) => el().querySelector<HTMLElement>(`[data-cf-field="${name}"]`);
  const input = (name: string) => field(name)!.querySelector<HTMLInputElement>('[data-cf-input]')!;
  const activeField = () => document.activeElement?.closest('[data-cf-field]')?.getAttribute('data-cf-field');
  const errorText = (name: string) => field(name)?.querySelector('.cf-field__msg-text')?.textContent?.trim() ?? null;
  const settle = () => fixture.whenStable();

  async function press(key: string, init: KeyboardEventInit = {}): Promise<KeyboardEvent> {
    const code = key.length === 1 ? `Key${key.toUpperCase()}` : key;
    const e = new KeyboardEvent('keydown', { key, code, bubbles: true, cancelable: true, ...init });
    (document.activeElement ?? document.body).dispatchEvent(e);
    await settle();
    return e;
  }

  async function type(name: string, text: string): Promise<void> {
    const i = input(name);
    i.focus();
    i.value = text;
    i.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  }

  async function start(mode: Mode, initial: Record<string, unknown> = {}): Promise<void> {
    host.mode.set(mode);
    host.initial.set(initial);
    await settle();
  }

  // cf-lookup searches through this; the FORM itself must never call it (or anything else).
  const lookupSource = { search: vi.fn(), resolve: vi.fn() } satisfies CfLookupSource;

  beforeEach(async () => {
    lookupSource.search.mockReset();
    lookupSource.resolve.mockReset();
    TestBed.configureTestingModule({
      providers: [
        provideCfBuiltIns(),
        provideCfLookupSource(() => lookupSource),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    fixture = TestBed.createComponent(Host);
    host = fixture.componentInstance;
    await settle();
  });

  it('Enter / Shift+Enter follow the layout order and skip read-only and hidden fields', async () => {
    expect(host.form().focusFirst()).toBe(true);
    expect(activeField()).toBe('tagNo');

    const order: (string | null | undefined)[] = [];
    for (let i = 0; i < 4; i++) {
      await press('Enter');
      order.push(activeField());
    }
    // netWt is read-only (calculated) and is skipped; purity is a CLOSED mat-select: Enter moves on
    expect(order).toEqual(['partyId', 'grossWt', 'stoneWt', 'purity']);
    const e = await press('Enter');
    expect(e.defaultPrevented).toBe(true);
    expect(activeField()).toBe('remarks');

    await press('Enter'); // textarea: Enter is a new line, focus stays
    expect(activeField()).toBe('remarks');

    host.form().focusField('purity');
    await press('Enter', { shiftKey: true });
    expect(activeField()).toBe('stoneWt');
  });

  it('shows client errors only after the field is touched or a submit was attempted', async () => {
    expect(el().querySelectorAll('.cf-field__msg').length).toBe(0);

    input('grossWt').focus();
    input('grossWt').blur();
    await settle();
    expect(errorText('grossWt')).toBe('FIELD_REQUIRED'); // default CF_TEXT_RESOLVER returns the code
    expect(errorText('tagNo')).toBeNull();
    // A native required input: `required` already means aria-required; the shown error sets aria-invalid.
    expect(input('grossWt').required).toBe(true);
    expect(input('grossWt').getAttribute('aria-invalid')).toBe('true');
    expect(input('tagNo').getAttribute('aria-invalid')).toBe('false');

    expect(host.form().submit()).toBe(false);
    await settle();
    expect(errorText('tagNo')).toBe('FIELD_REQUIRED');
    expect(errorText('partyId')).toBe('FIELD_REQUIRED');

    expect(host.form().focusFirstError()).toBe(true);
    expect(activeField()).toBe('tagNo');
  });

  it('shows an INLINE server error under its field (matched by serverName) and clears it on edit', async () => {
    await start('Edit', record);
    host.messages.set([{ code: 'WT_LIMIT', displayType: 'INLINE', text: 'Too heavy for this counter', field: 'GROSS_WT' }]);
    await settle();
    expect(errorText('grossWt')).toBe('Too heavy for this counter');

    await type('grossWt', '9');
    expect(errorText('grossWt')).toBeNull();
    expect(host.value()['grossWt']).toBe(9);
  });

  it('Detail mode renders formatted text, not editors', async () => {
    await start('Detail', record);
    expect(el().querySelectorAll('input, textarea, mat-select').length).toBe(0);
    const text = (name: string) => field(name)!.querySelector('.cf-input__value')!.textContent!.trim();
    expect(field('grossWt')!.classList).toContain('cf-field--readonly'); // a value, not a box to type in
    expect(text('grossWt')).toBe('10.255');
    expect(text('purity')).toBe('22K');
    expect(text('partyId')).toBe('Acme'); // the lookup shows its display field, not the id 3
    // A name stands left, although the lookup stores a number; a weight stands right.
    const align = (name: string) => field(name)!.querySelector<HTMLElement>('.cf-input__value')!.style.justifyContent;
    expect([align('partyId'), align('grossWt')]).toEqual(['', 'flex-end']);
    expect(field('partyId')!.querySelector('.cf-input--num')).toBeNull();
    expect(field('partyName')).toBeNull(); // hidden stays hidden
  });

  it('Copy clears keys (and the row version) and keeps the rest', async () => {
    await start('Copy', record);
    expect(input('tagNo').value).toBe('');
    expect(input('grossWt').value).toBe('10.255');
    expect(host.value()).toMatchObject({ id: null, tagNo: null, partyName: 'Acme' });
    expect(host.value()).not.toHaveProperty('rowVersion');
  });

  it('knows nothing about lookups: F2 on a plain field is left alone', async () => {
    input('grossWt').focus();
    const e = await press('F2');
    expect(e.defaultPrevented).toBe(false);
  });

  it('emits exitStart on Shift+Enter before the first field; focus stays for the template to move', async () => {
    host.form().focusFirst();
    await press('Enter', { shiftKey: true });
    expect(host.exits).toEqual(['start']);
    expect(activeField()).toBe('tagNo');

    expect(host.form().focusLast()).toBe(true);
    expect(activeField()).toBe('remarks'); // the last field ends in a textarea: Enter is a new line there
  });

  it('emits exitEnd on Enter past the last field', async () => {
    const short: FormLayout = { sections: [{ fields: ['tagNo', 'grossWt'] }] };
    fixture.destroy();
    @Component({
      imports: [CfForm],
      template: `<cf-form [entity]="entity" [layout]="layout" mode="Add" (exitEnd)="ended = ended + 1" />`,
    })
    class ShortHost {
      readonly entity = entity;
      readonly layout = short;
      ended = 0;
    }
    const f = TestBed.createComponent(ShortHost);
    await f.whenStable();
    const grossWt = (f.nativeElement as HTMLElement).querySelector<HTMLInputElement>('[data-cf-field="grossWt"] input')!;
    grossWt.focus();
    grossWt.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', code: 'Enter', bubbles: true, cancelable: true }));
    await f.whenStable();
    expect(f.componentInstance.ended).toBe(1);
  });

  it('offers the CfFormApi surface: valid, dirty, errors, modified, set, submit, focus*, describe', async () => {
    await start('Edit', record);
    const form = host.form();
    expect(form.valid()).toBe(true);
    expect(form.dirty()).toBe(false);
    expect(form.errors()).toEqual([]);

    const result = form.set({ stoneWt: 0.5 }, 'system');
    expect(result.changed).toEqual(['stoneWt', 'netWt']);
    expect(form.dirty()).toBe(true);
    expect([...form.modified()]).toEqual(['stoneWt', 'netWt']);

    form.set({ grossWt: null }); // a write counts as a touch, so its error shows at once
    expect(form.valid()).toBe(false);
    expect(form.errors()).toEqual([{ field: 'grossWt', label: 'GROSS_WT', text: 'FIELD_REQUIRED' }]);
    expect(form.submit()).toBe(false);

    expect(form.focusFirst()).toBe(true);
    expect(activeField()).toBe('partyId'); // tagNo is a primary key: read-only in Edit
    expect(form.describe()).toMatchObject({ mode: 'Edit', isValid: false });
  });

  it('never calls an API: no HTTP request and no lookup search while using the form', async () => {
    await start('Edit', record);
    await type('grossWt', '11');
    host.form().submit();
    await start('Copy', record);
    await start('Detail', record);
    TestBed.inject(HttpTestingController).verify(); // throws if any request was made
    expect(lookupSource.search).not.toHaveBeenCalled();
    expect(lookupSource.resolve).not.toHaveBeenCalled(); // records arrive with their display text
  });

  describe('Tab on a lookup with typed text (docs §6b "Leaving a lookup")', () => {
    const ACME = { id: 3, code: 'P3', name: 'Acme' };
    const ACORN = { id: 4, code: 'P4', name: 'Acorn' };
    beforeEach(() => {
      lookupSource.search.mockImplementation(async (_id: string, q: { text: string; exact: boolean }) => {
        const all = [ACME, ACORN];
        const rows = q.exact ? all.filter((r) => r.code === q.text) : all.filter((r) => r.name.toLowerCase().includes(q.text.toLowerCase()));
        return { rows, total: rows.length, columns: [] };
      });
    });

    it('resolves an exact code, then moves on like Enter', async () => {
      await type('partyId', 'P3');
      const e = await press('Tab');
      expect(e.defaultPrevented).toBe(true);
      expect(host.value()).toMatchObject({ partyId: 3, partyName: 'Acme' });
      expect(activeField()).toBe('grossWt');
    });

    it('Shift+Tab resolves and goes back', async () => {
      await type('partyId', 'P3');
      await press('Tab', { shiftKey: true });
      expect(host.value()).toMatchObject({ partyId: 3 });
      expect(activeField()).toBe('tagNo');
    });

    it('several matches keep the cursor in the field; a second Tab leaves, with the message', async () => {
      await type('partyId', 'Ac');
      await press('Tab');
      expect(activeField()).toBe('partyId');
      expect(host.value()['partyId'] ?? null).toBeNull();
      await press('Tab');
      expect(activeField()).toBe('grossWt');
      expect(errorText('partyId')).toBe('LOOKUP_CHOOSE');
      expect(input('partyId').value).toBe('Ac');
    });

    it('flush() (Save, Search, F9) resolves first; text it cannot resolve stops it with the cursor there', async () => {
      await type('partyId', 'Ac');
      input('grossWt').focus();
      expect(await host.form().flush()).toBe(false);
      await settle();
      expect(activeField()).toBe('partyId');
      expect(errorText('partyId')).toBe('LOOKUP_CHOOSE');

      await type('partyId', 'P3');
      expect(await host.form().flush()).toBe(true);
      expect(host.value()).toMatchObject({ partyId: 3 });
    });
  });

  describe('number editor', () => {
    it('is raw while focused (select-all), formatted on blur, and recalculates live', async () => {
      await start('Edit', { ...record, grossWt: 1234.5 });
      const i = input('grossWt');
      expect(i.value).toBe('1,234.500');
      expect(i.getAttribute('inputmode')).toBe('decimal');

      i.focus();
      await settle();
      expect(i.value).toBe('1234.5');
      expect([i.selectionStart, i.selectionEnd]).toEqual([0, 6]);

      await type('grossWt', '1,0.5'); // stray comma from fast typing
      expect(i.value).toBe('1,0.5'); // the typed text is not rewritten under the cursor
      expect(host.value()).toMatchObject({ grossWt: 10.5, netWt: 10.25 });

      i.blur();
      await settle();
      expect(i.value).toBe('10.500');
    });

    it('shows a scale error instead of rounding what the user typed', async () => {
      await type('grossWt', '1.2345');
      input('grossWt').blur();
      await settle();
      expect(host.value()['grossWt']).toBe(1.2345);
      expect(errorText('grossWt')).toBe('FIELD_SCALE_EXCEEDED');
      expect(input('grossWt').getAttribute('aria-invalid')).toBe('true');
    });
  });

  it('marks AI-filled values until a person confirms them', async () => {
    host.form().set({ grossWt: 5 }, 'ai');
    await settle();
    expect(field('grossWt')!.classList).toContain('cf-field--machine');
    expect(field('grossWt')!.getAttribute('data-cf-source')).toBe('ai');

    field('grossWt')!.querySelector<HTMLButtonElement>('[data-cf-action="confirm"]')!.click();
    await settle();
    expect(field('grossWt')!.classList).not.toContain('cf-field--machine');
  });

  it('highlights modified fields in Edit mode', async () => {
    await start('Edit', record);
    await type('stoneWt', '1');
    expect(field('stoneWt')!.classList).toContain('cf-field--dirty');
    expect(field('netWt')!.classList).toContain('cf-field--dirty');
    expect(field('grossWt')!.classList).not.toContain('cf-field--dirty');
    // The hint shows the old value, through the formatter (CF_CHANGED_FROM with { value }).
    expect(field('stoneWt')!.querySelector('.cf-field__hint')!.id).toBe(input('stoneWt').getAttribute('aria-describedby'));
  });

  describe('field frame (docs/design-system Field)', () => {
    it('puts the label above the box, linked to the input, with an asterisk when required', async () => {
      await start('Add');
      const label = field('grossWt')!.querySelector<HTMLLabelElement>('label.cf-field__label')!;
      expect(label.htmlFor).toBe(input('grossWt').id);
      expect(label.querySelector('.cf-req')).not.toBeNull();
      expect(field('stoneWt')!.querySelector('.cf-req')).toBeNull();
      expect(field('grossWt')!.querySelector('mat-form-field')).toBeNull();
      expect(input('grossWt').closest('.cf-input')!.classList).toContain('cf-input--num');
    });

    it('styles fields you cannot type in as read-only, and marks calculated ones', async () => {
      await start('Add');
      expect(field('netWt')!.classList).toContain('cf-field--readonly');
      expect(field('grossWt')!.classList).not.toContain('cf-field--readonly');
      expect(field('netWt')!.querySelector('.cf-calc-mark')?.textContent?.trim()).toBe('function');
      expect(field('grossWt')!.querySelector('.cf-calc-mark')).toBeNull();
    });

    it('shows the error line with the error class, never on a fresh form', async () => {
      await start('Add');
      expect(field('grossWt')!.classList).not.toContain('cf-field--error');
      host.form().submit();
      await settle();
      expect(field('grossWt')!.classList).toContain('cf-field--error');
      expect(field('grossWt')!.querySelector('.cf-field__msg')!.id).toBe(input('grossWt').getAttribute('aria-describedby'));
    });

    it('Enter on a machine-filled value confirms it, then moves on', async () => {
      await start('Add');
      host.form().set({ grossWt: 5 }, 'scale');
      await settle();
      expect(field('grossWt')!.querySelector('.cf-confirm')?.textContent).toContain('CF_SOURCE_SCALE');
      host.form().focusField('grossWt');
      await press('Enter');
      expect(field('grossWt')!.classList).not.toContain('cf-field--machine');
      expect(field('grossWt')!.querySelector('.cf-confirm')).toBeNull();
      expect(activeField()).toBe('stoneWt');
    });
  });
});
