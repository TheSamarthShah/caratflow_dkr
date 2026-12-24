import { computed, signal } from '@angular/core';

/** 'added' / 'refused' (unknown, sold, already on the bill): done. 'keep' = no answer: it stays first in the queue. */
export type ScanResult = 'added' | 'refused' | 'keep';
/** What push() answers for its own tag: 'keep' = no answer yet (still waiting), 'cleared' = another bill came. */
export type ScanOutcome = ScanResult | 'cleared';

interface Item {
  tagNo: string;
  /** Settles push()'s promise for this tag, once: its first result. */
  answer: (outcome: ScanOutcome) => void;
}

/**
 * Tag numbers waiting for their GET. A scanner can fire three tags before the first answer arrives, so scans are
 * handled strictly one after the other: never lost, and lines appear in scan order.
 */
export class ScanQueue {
  private readonly items = signal<readonly Item[]>([]);
  readonly waiting = computed(() => this.items().map((i) => i.tagNo));
  readonly busy = computed(() => this.items().length > 0);
  /** Stopped by a lost connection, with scans still waiting. */
  readonly stopped = signal(false);
  private running: symbol | null = null;

  constructor(private readonly handle: (tagNo: string) => Promise<ScanResult>) {}

  /**
   * Queues a tag. The promise answers THIS tag's first result (F8 / F9 / F10 wait for it); a scanner just fires and
   * forgets. A tag that got no answer ('keep') stays queued for retry() although its promise has answered.
   */
  push(tagNo: string): Promise<ScanOutcome> {
    const outcome = new Promise<ScanOutcome>((resolve) => {
      let answered = false;
      const answer = (o: ScanOutcome) => {
        if (!answered) resolve(o);
        answered = true;
      };
      this.items.update((list) => [...list, { tagNo, answer }]);
    });
    void this.pump();
    return outcome;
  }

  retry(): Promise<void> {
    return this.pump();
  }

  /** Another bill is on the screen: its predecessor's scans must not reach it. */
  clear(): void {
    this.running = null;
    for (const item of this.items()) item.answer('cleared');
    this.items.set([]);
    this.stopped.set(false);
  }

  private async pump(): Promise<void> {
    if (this.running) return; // the running loop reaches the new scan by itself
    const run = (this.running = Symbol('scan'));
    this.stopped.set(false);
    while (this.items().length) {
      const item = this.items()[0];
      const result = await this.handle(item.tagNo);
      if (this.running !== run) return; // cleared meanwhile
      item.answer(result);
      if (result === 'keep') {
        // Tags behind it get no answer either until retry(): their push() must not wait forever (F9 would hang).
        for (const behind of this.items()) behind.answer('keep');
        this.stopped.set(true);
        break;
      }
      this.items.update((list) => list.slice(1));
    }
    this.running = null;
  }
}
