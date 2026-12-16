import { EntityDef } from '@cf/ui/core';
import { describe, expect, it } from 'vitest';
import { CfDraft, clearDrafts, draftKey, DraftStore, withoutSecrets } from './draft-store';

/** In-memory Storage, so specs never touch the real localStorage. */
function memoryStorage(): Storage {
  const data = new Map<string, string>();
  return {
    get length() { return data.size; },
    key: (i) => [...data.keys()][i] ?? null,
    getItem: (k) => data.get(k) ?? null,
    setItem: (k, v) => void data.set(k, v),
    removeItem: (k) => void data.delete(k),
    clear: () => data.clear(),
  };
}

const draft: CfDraft = { version: 1, savedAt: '2026-12-16T10:42:00Z', mode: 'Edit', base: { id: 7, rowVersion: 3 }, values: { id: 7, name: 'A' } };

describe('draft key', () => {
  it('separates users and records, and is off without a scope', () => {
    expect(draftKey('ACME:u1', 'party', 7)).toBe('cf.draft.ACME:u1.party.7');
    expect(draftKey('ACME:u2', 'party', 7)).not.toBe(draftKey('ACME:u1', 'party', 7));
    expect(draftKey('ACME:u1', 'party', null)).toBe('cf.draft.ACME:u1.party.new');
    // No known user: no shared bucket that the next cashier would see.
    expect(draftKey(null, 'party', 7)).toBeNull();
  });
});

describe('DraftStore', () => {
  it('round-trips a draft, keeping the loaded rowVersion', () => {
    const store = new DraftStore('k', memoryStorage());
    expect(store.save(draft)).toBe(true);
    expect(store.load()).toEqual(draft);
    store.clear();
    expect(store.load()).toBeNull();
  });

  it('treats junk, old versions and a throwing storage as "no draft"', () => {
    const storage = memoryStorage();
    storage.setItem('k', '{not json');
    expect(new DraftStore('k', storage).load()).toBeNull();
    storage.setItem('k', JSON.stringify({ ...draft, version: 0 }));
    expect(new DraftStore('k', storage).load()).toBeNull();

    const broken = { getItem: () => { throw new Error('blocked'); }, setItem: () => { throw new Error('quota'); },
      removeItem: () => { throw new Error('blocked'); } };
    const store = new DraftStore('k', broken);
    expect(store.load()).toBeNull();
    expect(store.save(draft)).toBe(false);
    expect(() => store.clear()).not.toThrow();
    expect(new DraftStore('k', null).save(draft)).toBe(false);
  });

  it('clearDrafts removes one scope only (logout)', () => {
    const storage = memoryStorage();
    storage.setItem('cf.draft.ACME:u1.party.new', '1');
    storage.setItem('cf.draft.ACME:u1.rate.new', '1');
    storage.setItem('cf.draft.ACME:u2.party.new', '1');
    storage.setItem('other', '1');
    clearDrafts('ACME:u1', storage);
    expect([...Array(storage.length).keys()].map((i) => storage.key(i))).toEqual(['cf.draft.ACME:u2.party.new', 'other']);
  });
});

describe('withoutSecrets', () => {
  it('drops secret fields (a PAN never reaches localStorage)', () => {
    const entity: EntityDef = { name: 'p', rowKey: 'id', fields: [
      { name: 'id', label: 'ID', type: 'number' }, { name: 'pan', label: 'PAN', type: 'text', secret: true }] };
    expect(withoutSecrets(entity, { id: 1, pan: 'ABCDE1234F', other: 2 })).toEqual({ id: 1, other: 2 });
  });
});
