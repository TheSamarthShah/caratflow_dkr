import { Injectable } from '@angular/core';
import { CfLookupQuery, CfLookupResult, CfLookupSource, LookupColumn } from '@cf/ui/core';

export interface FakeParty extends Record<string, unknown> {
  id: number;
  code: string;
  name: string;
  phone: string;
  stateCode: string;
}

const FIRST = ['Shree', 'Mahalaxmi', 'Kundan', 'Sona', 'Rajesh', 'Navkar', 'Shubh', 'Ratna', 'Om', 'Jay Ambe'];
const LAST = ['Jewellers', 'Gold House', 'Bullion', 'Ornaments', 'Karigar'];
const STATES = ['24', '27', '08', '29', '33']; // GST state codes: GJ, MH, RJ, KA, TN

/** 50 deterministic parties: P001 … P050, phones 98250 00001 … */
export const FAKE_PARTIES: readonly FakeParty[] = Array.from({ length: 50 }, (_, i) => ({
  id: i + 1,
  code: `P${String(i + 1).padStart(3, '0')}`,
  name: `${FIRST[i % FIRST.length]} ${LAST[Math.floor(i / FIRST.length) % LAST.length]}`,
  phone: `98250${String(i + 1).padStart(5, '0')}`,
  stateCode: STATES[i % STATES.length],
}));

const COLUMNS: LookupColumn[] = [
  { field: 'code', label: 'PARTY_CODE', width: 90 },
  { field: 'name', label: 'PARTY_NAME' },
  { field: 'phone', label: 'PARTY_PHONE', width: 130 },
  { field: 'stateCode', label: 'PARTY_STATE', width: 80 },
];

const GIVEN = ['Meena', 'Ravi', 'Hetal', 'Kiran', 'Nisha', 'Amit', 'Pooja', 'Suresh', 'Bhavna', 'Jignesh'];
const FAMILY = ['Patel', 'Shah', 'Mehta', 'Desai', 'Joshi'];

/** 50 deterministic counter customers for the sale playground: C001 … C050, phones 99090 00001 … */
export const FAKE_CUSTOMERS: readonly FakeParty[] = Array.from({ length: 50 }, (_, i) => ({
  id: i + 1,
  code: `C${String(i + 1).padStart(3, '0')}`,
  name: `${GIVEN[i % GIVEN.length]} ${FAMILY[Math.floor(i / GIVEN.length) % FAMILY.length]}`,
  phone: `99090${String(i + 1).padStart(5, '0')}`,
  stateCode: '24',
}));

/** Simulated network latency, so the debounce, stale-response and "searching…" paths get exercised. */
export const FAKE_LATENCY_MS = 200;

export const SALE_TAGS = Array.from({ length: 50 }, (_, i) => ({
  id: i + 1, tagNo: 'T' + String(i + 1).padStart(4, '0'),
  grossWt: [12.345, 8.125, 4.65][i % 3], stoneWt: [0.345, 0.125, 0.15][i % 3],
  purity: [91.6, 75, 99.9][i % 3],
}));

/**
 * Stand-in for the real app source (one `POST /api/lookup/{id}` backed by a server-side registry).
 * Exact = code or phone; otherwise name/code "contains". Provided on the dev route only.
 */
@Injectable()
export class FakePartyLookupSource implements CfLookupSource {
  async search(id: string, query: CfLookupQuery): Promise<CfLookupResult> {
    await delay();
    if (id === 'item.tag') {
      const text = query.text.trim().toUpperCase();
      const rows = SALE_TAGS.filter(t => query.exact ? t.tagNo === text : t.tagNo.includes(text));
      const { index, size } = query.page;
      return {
        rows: rows.slice(index * size, index * size + size), total: rows.length,
        columns: [{ field: 'tagNo', label: 'TAG_NO' }, { field: 'grossWt', label: 'TAG_GROSS_WT' }],
      };
    }
    const parties = id === 'party.supplier' ? FAKE_PARTIES : id === 'party.customer' ? FAKE_CUSTOMERS : null;
    if (!parties) return { rows: [], total: 0, columns: COLUMNS };
    const text = query.text.trim().toLowerCase();
    const rows = query.exact
      ? parties.filter((p) => p.code.toLowerCase() === text || p.phone === text)
      : parties.filter((p) => !text || p.name.toLowerCase().includes(text) || p.code.toLowerCase().includes(text));
    const { index, size } = query.page;
    return { rows: rows.slice(index * size, index * size + size), total: rows.length, columns: COLUMNS };
  }

  async resolve(_id: string, values: unknown[]): Promise<Record<string, unknown>[]> {
    await delay();
    if (_id === 'item.tag') return SALE_TAGS.filter(t => values.includes(t.id));
    if (_id === 'party.customer') return FAKE_CUSTOMERS.filter((p) => values.includes(p.id));
    return FAKE_PARTIES.filter((p) => values.includes(p.id));
  }
}

function delay(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, FAKE_LATENCY_MS));
}
