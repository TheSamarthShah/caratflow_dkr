import { Component, signal, Type, viewChild } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { CF_ERROR_LOGGER, EntityDef, Mode, provideCfEditors } from '@cf/ui/core';
import { CfTextEditor } from '@cf/ui/editors';
import { beforeEach, describe, expect, it } from 'vitest';
import { CfForm } from './cf-form';

/**
 * Focus asked for before the editors exist (docs/cf-ui-design.md §6, "Focus before the editors load").
 * Editors load lazily, so on a fresh screen `focusFirst()` runs while the form has no fields yet. The form keeps the
 * wish and carries it out once the fields are drawn, unless the user has clicked or moved the focus meanwhile.
 *
 * Every editor here is the gated 'slow' type (or the failing 'broken' one), so nothing else is pending and the test
 * decides when the chunk "arrives". whenStable() would wait for the gate, so before it opens we only detectChanges().
 */
let openGate: () => void = () => undefined;
let gate: Promise<Type<unknown>>;
function newGate(): void {
  gate = new Promise((resolve) => (openGate = () => resolve(CfTextEditor)));
}

const entity: EntityDef = {
  name: 'slowItem',
  rowKey: 'id',
  fields: [
    { name: 'id', label: 'ID', type: 'slow', storage: 'text', key: 'auto', access: 'hidden' },
    { name: 'code', label: 'CODE', type: 'slow', storage: 'text', required: true },
    { name: 'name', label: 'NAME', type: 'slow', storage: 'text', required: true },
    { name: 'note', label: 'NOTE', type: 'slow', storage: 'text' },
  ],
};

@Component({
  imports: [CfForm],
  template: `
    <input id="outside" />
    @if (show()) {
      <cf-form [entity]="entity()" [mode]="mode()" [(value)]="value" />
    }
  `,
})
class Host {
  readonly entity = signal<EntityDef>(entity);
  readonly mode = signal<Mode>('Add');
  readonly show = signal(true);
  readonly value = signal<Record<string, unknown>>({});
  readonly form = viewChild.required(CfForm);
}

describe('cf-form: focus asked for before the editors have loaded', () => {
  let fixture: ComponentFixture<Host>;
  let host: Host;

  const el = () => fixture.nativeElement as HTMLElement;
  const input = (name: string) => el().querySelector<HTMLInputElement>(`[data-cf-field="${name}"] [data-cf-input]`);
  const activeField = () => document.activeElement?.closest('[data-cf-field]')?.getAttribute('data-cf-field') ?? null;
  const outside = () => el().querySelector<HTMLInputElement>('#outside')!;
  const errorText = (name: string) =>
    el().querySelector(`[data-cf-field="${name}"] .cf-field__msg-text`)?.textContent?.trim() ?? null;

  function setup(entityDef: EntityDef = entity): void {
    newGate();
    TestBed.configureTestingModule({
      providers: [
        provideCfEditors({
          slow: () => gate,
          broken: () => Promise.reject(new Error('chunk failed')),
        }),
        { provide: CF_ERROR_LOGGER, useValue: () => undefined },
      ],
    });
    fixture = TestBed.createComponent(Host);
    host = fixture.componentInstance;
    host.entity.set(entityDef);
    document.body.appendChild(fixture.nativeElement);
    fixture.detectChanges();
  }

  /** The editor chunk "arrives": the fields render and the stored wish (if any) is carried out. */
  async function arrive(): Promise<void> {
    openGate();
    await fixture.whenStable();
  }

  beforeEach(() => {
    (document.activeElement as HTMLElement | null)?.blur();
  });

  it('focusFirst() before the editors exist puts the cursor in the first field once they arrive', async () => {
    setup();
    expect(input('code')).toBeNull(); // not drawn yet
    expect(host.form().focusFirst()).toBe(true); // "will do": a field to focus exists
    expect(activeField()).toBeNull();

    await arrive();
    expect(activeField()).toBe('code');
  });

  it('focusField() is kept the same way', async () => {
    setup();
    host.form().focusField('name');
    await arrive();
    expect(activeField()).toBe('name');
  });

  it('focusLast() is kept the same way', async () => {
    setup();
    host.form().focusLast();
    await arrive();
    expect(activeField()).toBe('note');
  });

  it('a later wish replaces an earlier one', async () => {
    setup();
    host.form().focusFirst();
    host.form().focusField('note');
    await arrive();
    expect(activeField()).toBe('note');
  });

  it('never takes the focus back after the user clicked somewhere', async () => {
    setup();
    host.form().focusFirst();
    outside().dispatchEvent(new Event('pointerdown', { bubbles: true }));
    await arrive();
    expect(activeField()).toBeNull();
  });

  it('never takes the focus back when the focus moved meanwhile (keyboard, another screen part)', async () => {
    setup();
    host.form().focusFirst();
    outside().focus();
    await arrive();
    expect(document.activeElement).toBe(outside());
  });

  it('a key pressed while nothing has the focus does NOT cancel it (impatient cashier on a slow PC)', async () => {
    setup();
    host.form().focusFirst();
    document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'a', bubbles: true }));
    await arrive();
    expect(activeField()).toBe('code');
  });

  it('works out the target when it is carried out: mode or errors may change meanwhile', async () => {
    setup();
    host.form().focusFirst();
    host.mode.set('Detail'); // nothing editable any more
    fixture.detectChanges();
    await arrive();
    expect(activeField()).toBeNull();
  });

  it('focusFirstError() picks the field that shows an error when the editors arrive', async () => {
    setup();
    host.value.set({ code: 'A1' });
    fixture.detectChanges();
    host.form().submit(); // name is required and empty → shown
    expect(host.form().focusFirstError()).toBe(true);
    await arrive();
    expect(activeField()).toBe('name');
  });

  it('a field whose editor failed to load is skipped: the next field gets the cursor', async () => {
    setup({
      ...entity,
      fields: entity.fields.map((f) => (f.name === 'code' ? { ...f, type: 'broken' } : f)),
    });
    host.form().focusFirst();
    await arrive();
    expect(input('code')).toBeNull();
    expect(activeField()).toBe('name');
  });

  it('a form destroyed before its editors arrive drops the wish', async () => {
    setup();
    host.form().focusFirst();
    host.show.set(false);
    fixture.detectChanges();
    await arrive();
    expect(activeField()).toBeNull();
  });

  it('once ready, focusFirst() focuses at once and still reports true', async () => {
    setup();
    await arrive();
    expect(host.form().focusFirst()).toBe(true);
    expect(activeField()).toBe('code');
  });

  it('leaving the greeted (still untouched) first field by mouse shows no red "required"', async () => {
    setup();
    host.form().focusFirst();
    await arrive();
    expect(activeField()).toBe('code');

    outside().dispatchEvent(new Event('pointerdown', { bubbles: true }));
    outside().focus(); // blur on code
    await fixture.whenStable();
    expect(errorText('code')).toBeNull();
  });

  it('a field the user worked in still shows "required" when left empty', async () => {
    setup();
    host.form().focusFirst();
    await arrive();
    const code = input('code')!;
    code.dispatchEvent(new KeyboardEvent('keydown', { key: 'x', bubbles: true }));
    outside().focus();
    await fixture.whenStable();
    expect(errorText('code')).not.toBeNull();
  });
});
