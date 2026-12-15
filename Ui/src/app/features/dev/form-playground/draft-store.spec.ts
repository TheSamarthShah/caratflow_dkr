import { describe, expect, it } from 'vitest';
import { DraftStore, ScreenDraft } from './draft-store';

const draft: ScreenDraft = {
  version: 1,
  savedAt: '2026-12-15T04:00:00.000Z',
  mode: 'Add',
  base: { header: {} },
  values: { header: { tagNo: 'T-1' } },
};

function memory(initial: Record<string, string> = {}) {
  const data = { ...initial };
  return {
    data,
    getItem: (k: string) => data[k] ?? null,
    setItem: (k: string, v: string) => void (data[k] = v),
    removeItem: (k: string) => void delete data[k],
  };
}

describe('DraftStore', () => {
  it('saves, loads and clears a draft', () => {
    const store = new DraftStore('k', memory());
    expect(store.load()).toBeNull();
    expect(store.save(draft)).toBe(true);
    expect(store.load()).toEqual(draft);
    store.clear();
    expect(store.load()).toBeNull();
  });

  it('treats a corrupt or foreign entry as "no draft" instead of breaking the screen', () => {
    expect(new DraftStore('k', memory({ k: '{not json' })).load()).toBeNull();
    expect(new DraftStore('k', memory({ k: JSON.stringify({ version: 2 }) })).load()).toBeNull();
  });

  it('never throws when the browser refuses storage (quota full, blocked)', () => {
    const broken = {
      getItem: () => {
        throw new Error('SecurityError');
      },
      setItem: () => {
        throw new Error('QuotaExceededError');
      },
      removeItem: () => {
        throw new Error('SecurityError');
      },
    };
    const store = new DraftStore('k', broken);
    expect(store.load()).toBeNull();
    expect(store.save(draft)).toBe(false);
    expect(() => store.clear()).not.toThrow();
    expect(new DraftStore('k', null).save(draft)).toBe(false); // no storage at all
  });
});
