import { computed, signal } from '@angular/core';

/** 'keep' = no answer: the scan stays first in the queue until retry() or the next scan. */
export type ScanResult = 'done' | 'keep';

/**
 * Tag numbers waiting for their GET. A scanner can fire three tags before the first answer arrives, so scans are
 * handled strictly one after the other: never lost, and lines appear in scan order.
 */
export class ScanQueue {
  private readonly items = signal<readonly string[]>([]);
  readonly waiting = this.items.asReadonly();
  readonly busy = computed(() => this.items().length > 0);
  /** Stopped by a lost connection, with scans still waiting. */
  readonly stopped = signal(false);
  private running: symbol | null = null;

  constructor(private readonly handle: (tagNo: string) => Promise<ScanResult>) {}

  push(tagNo: string): Promise<void> {
    this.items.update((list) => [...list, tagNo]);
    return this.pump();
  }

  retry(): Promise<void> {
    return this.pump();
  }

  /** Another bill is on the screen: its predecessor's scans must not reach it. */
  clear(): void {
    this.running = null;
    this.items.set([]);
    this.stopped.set(false);
  }

  private async pump(): Promise<void> {
    if (this.running) return; // the running loop reaches the new scan by itself
    const run = (this.running = Symbol('scan'));
    this.stopped.set(false);
    while (this.items().length) {
      const result = await this.handle(this.items()[0]);
      if (this.running !== run) return; // cleared meanwhile
      if (result === 'keep') {
        this.stopped.set(true);
        break;
      }
      this.items.update((list) => list.slice(1));
    }
    this.running = null;
  }
}
