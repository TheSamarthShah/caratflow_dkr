import { Page } from '@playwright/test';
import { Api, Tag } from './api';

/**
 * Made-up data for one spec, through the owner's API: shop details if missing, a 22K rate of the spec's own (so its
 * expected prices are exact and independent of the other specs), and new plain 22K rings.
 */
export async function prepare(rate: string, grosses: string[]): Promise<Tag[]> {
  const owner = await Api.owner();
  try {
    await owner.ensureShopDetails();
    await owner.addRate('AU916', rate, String(Number(rate) - 200));
    const tags: Tag[] = [];
    for (const gross of grosses) tags.push(await owner.addTag({ category: 'RING', purity: 'AU916', gross, makingPerGram: '450' }));
    return tags;
  } finally {
    await owner.dispose();
  }
}

/** The bill id of the bill on the screen, from its address. */
export function billIdOf(page: Page): number {
  const m = /\/sales\/bill\/(\d+)/.exec(page.url());
  if (!m) throw new Error(`not on a stored bill: ${page.url()}`);
  return Number(m[1]);
}

/** POSTED and VOID bills of today that carry this tag (the list's tag filter ignores the dates: one tag, its bills). */
export async function billsWithTag(tagNo: string): Promise<{ invoiceNo: string; status: string; netPayable: number }[]> {
  const owner = await Api.owner();
  try {
    const res = await owner.post<{ rows: { invoiceNo: string; status: string; netPayable: number }[] }>('sales/invoices/list', { tagNo, page: { index: 0, size: 50 } });
    return res.rows;
  } finally {
    await owner.dispose();
  }
}

/** Who created this bill, from the change history (D15): the user the server recorded, not what a screen says. */
export async function createdBy(billId: number): Promise<string | null> {
  const owner = await Api.owner();
  try {
    const rows = await owner.post<{ userId: string | null; action: string; tableName: string }[]>('audit/history', {
      tableName: 'sales.invoice', rowKey: String(billId), query: { page: { index: 0, size: 50 } },
    });
    return rows.find((r) => r.action === 'CREATED')?.userId ?? null;
  } finally {
    await owner.dispose();
  }
}

/** Held drafts that carry this tag (a lost save must not leave a second, stray draft behind). */
export async function draftsWithTag(tagId: number): Promise<number[]> {
  const owner = await Api.owner();
  try {
    const drafts = await owner.post<{ id: number }[]>('sales/invoices/drafts/list', { page: { index: 0, size: 200 } });
    const ids: number[] = [];
    for (const d of drafts ?? []) {
      const bill = await owner.get<{ lines: { tagId: number }[] }>(`sales/invoices/${d.id}`);
      if (bill.lines.some((l) => l.tagId === tagId)) ids.push(d.id);
    }
    return ids;
  } finally {
    await owner.dispose();
  }
}
