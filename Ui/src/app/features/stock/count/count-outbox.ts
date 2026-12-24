import { signal } from '@angular/core';
import { newUuid } from '../../../core/data/uuid';

/** One scan that has no answer yet, as kept in the browser's storage. */
export interface WaitingScan {
  /** The scan key: sent again with the same one, it is never counted twice. */
  key: string;
  countId: number;
  code: string;
  typed: boolean;
  /** When it was read (this PC's clock, ms). Only the difference to "now" is ever sent. */
  at: number;
  /** Order within the same millisecond. */
  n: number;
  /** Who read it, by name: shown to the next person on this PC. */
  by: string;
  /** Set when the server refused it for good (the count ended first): why. */
  refused?: string;
}

type Store = Pick<Storage, 'getItem' | 'setItem' | 'removeItem' | 'key' | 'length'>;
const PREFIX = 'cf.count.scan.';

/**
 * Scans waiting for their answer, in localStorage, so a refresh, a crash or an expired session loses none.
 *
 * - One entry PER SCAN, not one list: two tabs then never overwrite each other's scans.
 * - The key holds `{client}:{user}:{branch}`: the server records who scanned, so a scan is only ever sent by the person
 *   who made it. Signing out keeps them (unlike form drafts): they wait until that person is back.
 * - Storage full or blocked: scans still wait in memory and `unsafe` tells the screen to say so.
 */
export class CountOutbox {
  readonly unsafe = signal(false);
  /** Scans of an ended count: shown until the person has noted them. */
  readonly refused = signal<readonly WaitingScan[]>([]);
  /** Names of other people whose scans wait on this PC. */
  readonly others: readonly string[];
  private readonly items = new Map<string, WaitingScan>();
  private n = 0;

  constructor(private readonly scope: string, private readonly by: string, private readonly store: Store | null = safeStorage()) {
    const others = new Set<string>();
    for (const [name, scan] of this.stored()) {
      if (name.startsWith(this.prefix)) this.items.set(scan.key, scan);
      else if (name.startsWith(`${PREFIX}${scope.split(':')[0]}:`) && !scan.refused) others.add(scan.by);
    }
    this.others = [...others];
    this.showRefused();
  }

  /** Keys still to be sent, in the order they were read. */
  waiting(): string[] {
    return [...this.items.values()].filter((s) => !s.refused).sort((a, b) => a.at - b.at || a.n - b.n).map((s) => s.key);
  }

  get(key: string): WaitingScan | undefined {
    return this.items.get(key);
  }

  add(countId: number, code: string, typed: boolean): WaitingScan {
    const scan: WaitingScan = { key: newUuid(), countId, code, typed, at: Date.now(), n: this.n++, by: this.by };
    this.write(scan);
    return scan;
  }

  /** Answered: the server has it. */
  remove(key: string): void {
    this.items.delete(key);
    try { this.store?.removeItem(this.prefix + key); } catch { /* blocked storage: it was never written */ }
  }

  refuse(key: string, why: string): void {
    const scan = this.items.get(key);
    if (!scan) return;
    this.write({ ...scan, refused: why });
    this.showRefused();
  }

  /** The person has noted the refused scans. */
  forgetRefused(): void {
    for (const scan of this.refused()) this.remove(scan.key);
    this.showRefused();
  }

  private get prefix() { return `${PREFIX}${this.scope}.`; }

  private showRefused() {
    this.refused.set([...this.items.values()].filter((s) => s.refused).sort((a, b) => a.at - b.at || a.n - b.n));
  }

  private write(scan: WaitingScan) {
    this.items.set(scan.key, scan);
    try {
      if (!this.store) throw new Error('no storage');
      this.store.setItem(this.prefix + scan.key, JSON.stringify(scan));
    } catch {
      this.unsafe.set(true);
    }
  }

  private stored(): [string, WaitingScan][] {
    const found: [string, WaitingScan][] = [];
    try {
      for (let i = 0; i < (this.store?.length ?? 0); i++) {
        const name = this.store!.key(i)!;
        if (!name.startsWith(PREFIX)) continue;
        try {
          const scan = JSON.parse(this.store!.getItem(name)!) as WaitingScan;
          if (scan?.key && scan.code) found.push([name, scan]);
        } catch { /* not ours to read: left alone */ }
      }
    } catch { /* blocked storage holds nothing */ }
    return found;
  }
}

function safeStorage(): Store | null {
  try { return localStorage; } catch { return null; }
}
