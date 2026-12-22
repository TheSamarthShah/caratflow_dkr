import { afterEach, describe, expect, it, vi } from 'vitest';
import { newUuid } from './uuid';

/** The browser's own crypto, kept before a test replaces the global one. */
const realCrypto = globalThis.crypto;

const V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

describe('newUuid', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('works where crypto.randomUUID does not exist (a shop PC on http://192.168.x.x)', () => {
    // Only getRandomValues is left, as in a page that is not a secure context.
    vi.stubGlobal('crypto', { getRandomValues: (a: Uint8Array<ArrayBuffer>) => realCrypto.getRandomValues(a) });
    expect((crypto as Partial<Crypto>).randomUUID).toBeUndefined();
    expect(newUuid()).toMatch(V4);
  });

  it('sets the version and variant bits whatever the random bytes are', () => {
    const fill = (value: number) => ({ getRandomValues: <T extends ArrayBufferView | null>(a: T) => ((a as unknown as Uint8Array).fill(value), a) });
    expect(newUuid(fill(0xff))).toBe('ffffffff-ffff-4fff-bfff-ffffffffffff');
    expect(newUuid(fill(0))).toBe('00000000-0000-4000-8000-000000000000');
  });

  it('gives a new value each time', () => {
    expect(new Set(Array.from({ length: 100 }, () => newUuid())).size).toBe(100);
  });
});
