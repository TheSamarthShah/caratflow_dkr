import { computed, signal } from '@angular/core';
import { FieldMessage } from '@cf/ui/core';
import { failureOf, serverErrorText } from './api-failure';

/**
 * One write that must never happen twice (a batch of old gold, a purchase bill): while its answer is lost, nothing else can be done, and the very same body
 * goes again. The body holds the key the server recognises it by. A plain class the screen creates; it draws nothing.
 */
export class OneWrite<Body> {
  readonly busy = signal(false);
  /** Sent, and nobody knows whether it was saved. */
  readonly lost = signal<Body | null>(null);
  readonly locked = computed(() => this.busy() || !!this.lost());
  readonly error = signal<string | null>(null);
  readonly inline = signal<readonly FieldMessage[]>([]);

  /** @param fields what has a box on the screen (names, or a test): those messages go into `inline`, all others into `error`. */
  constructor(private readonly fields: readonly string[] | ((field: string) => boolean), private readonly noAnswer: () => string) {}

  /** Answers true when the write is stored (`done` has run). */
  async run<T>(body: Body, call: (body: Body) => Promise<T>, done: (answer: T) => void): Promise<boolean> {
    const doubt = !!this.lost();
    this.busy.set(true);
    this.error.set(null);
    this.inline.set([]);
    try {
      done(await call(body));
      this.lost.set(null);
      return true;
    } catch (error) {
      const failure = failureOf(error);
      // Signed out or throttled says nothing about an earlier try: still not known.
      const unknown = failure.unknown || (doubt && [401, 429].includes(failure.status));
      this.lost.set(unknown ? body : null);
      const { fields } = this;
      const hasBox = typeof fields === 'function' ? fields : (field: string) => fields.includes(field);
      const inline = unknown ? [] : failure.messages.filter((m) => m.field && hasBox(m.field));
      this.inline.set(inline.map((m) => ({ code: m.code, text: m.text, field: m.field!, displayType: 'INLINE' })));
      const rest = failure.messages.filter((m) => !inline.includes(m)).map((m) => m.text).join(' ');
      if (rest || !inline.length) this.error.set(serverErrorText(failure) ?? (rest || this.noAnswer()));
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
