import { EnvironmentProviders, Injectable, InjectionToken, inject } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { FieldDef } from '../models/field';
import {
  CfRegistry,
  provideCfEditors,
  provideCfFormatters,
  provideCfOptionSources,
  provideCfValidators,
} from './registry';
import { CF_LOOKUP_SOURCE, CfLookupSource, provideCfLookupSource } from './lookup';

class TextEditor {}
class NumberEditor {}
class AppNumberEditor {}

const weight: FieldDef = { name: 'w', label: 'W', type: 'weight', storage: 'number' };

@Injectable()
class PartyLookupSource implements CfLookupSource {
  search = async () => ({ rows: [{ id: 1 }], total: 1, columns: [] });
  resolve = async () => [{ id: 1 }];
}

describe('CfRegistry', () => {
  const setup = (...providers: EnvironmentProviders[]) => {
    TestBed.configureTestingModule({ providers });
    return TestBed.inject(CfRegistry);
  };

  it('is empty without registrations', () => {
    const r = setup();
    expect(r.editorFor(weight)).toBeUndefined();
    expect(r.validators).toEqual({});
  });

  it('merges batches in order; a later entry replaces a built-in', async () => {
    const r = setup(
      provideCfEditors({ text: () => TextEditor, number: () => NumberEditor }), // library built-ins
      provideCfEditors({ number: () => Promise.resolve(AppNumberEditor) }), // app override, lazy
    );
    expect(await r.editorFor({ name: 'a', label: 'A', type: 'text' })!()).toBe(TextEditor);
    expect(await r.editorFor({ name: 'n', label: 'N', type: 'number' })!()).toBe(AppNumberEditor);
  });

  it('a custom type falls back to its storage editor and formatter', async () => {
    const r = setup(
      provideCfEditors({ number: () => NumberEditor }),
      provideCfFormatters({ number: (v) => `#${v}` }),
    );
    expect(await r.editorFor(weight)!()).toBe(NumberEditor);
    expect(r.formatterFor(weight)!(5, weight)).toBe('#5');
  });

  it('a type-specific entry wins over the storage fallback', () => {
    const r = setup(provideCfFormatters({ number: () => 'number', weight: () => 'weight' }));
    expect(r.formatterFor(weight)!(1, weight)).toBe('weight');
  });

  it('factories run in an injection context, so entries can use inject()', async () => {
    const BRANCHES = new InjectionToken<string[]>('BRANCHES', { factory: () => ['HQ', 'Annex'] });
    const r = setup(
      provideCfOptionSources(() => {
        const branches = inject(BRANCHES);
        return { branches: async () => branches.map((b) => ({ code: b, label: b })) };
      }),
    );
    expect(await r.optionSource('branches')!()).toEqual([{ code: 'HQ', label: 'HQ' }, { code: 'Annex', label: 'Annex' }]);
    expect(r.optionSource('nope')).toBeUndefined();
  });

  it('exposes merged validators for the engines', () => {
    const r = setup(provideCfValidators({ even: (v) => (Number(v) % 2 ? { code: 'ODD' } : null) }));
    expect(r.validators['even'](3, weight)).toEqual({ code: 'ODD' });
  });

  it('has no data-source registry: components never load or save (docs §0.7)', () => {
    expect('dataSource' in setup()).toBe(false);
  });

  it('provideCfLookupSource accepts a class or a factory', async () => {
    setup(provideCfLookupSource(PartyLookupSource));
    expect(TestBed.inject(CF_LOOKUP_SOURCE)).toBeInstanceOf(PartyLookupSource);

    TestBed.resetTestingModule();
    const fake: CfLookupSource = { search: async () => ({ rows: [], total: 0, columns: [] }), resolve: async () => [] };
    setup(provideCfLookupSource(() => fake));
    expect(TestBed.inject(CF_LOOKUP_SOURCE)).toBe(fake);
  });
});
