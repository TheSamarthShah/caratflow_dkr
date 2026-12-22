/**
 * A random UUID (version 4), e.g. for a bill's save key.
 *
 * Not `crypto.randomUUID()`: browsers offer it only in a "secure context" (HTTPS or localhost). A shop PC that opens
 * the app as http://192.168.x.x has no randomUUID and would crash on it. `crypto.getRandomValues` is available on
 * every page and is just as random (a cryptographic generator), so the UUID is built from its 16 bytes.
 */
export function newUuid(source: Pick<Crypto, 'getRandomValues'> = crypto): string {
  const b = source.getRandomValues(new Uint8Array(16));
  b[6] = (b[6] & 0x0f) | 0x40; // version 4: random
  b[8] = (b[8] & 0x3f) | 0x80; // variant 1 (RFC 9562)
  const hex = Array.from(b, (x) => x.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
