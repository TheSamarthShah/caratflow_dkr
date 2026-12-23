import { computed, Signal } from '@angular/core';
import { FieldMessage } from '../models/message';
import { SaveObj } from '../models/save-obj.model';
import { CfFormApi, CfGridApi, CfPart, CfPartError, CfRoutedMessages } from '../models/screen';
import { cellKey } from './grid-change-tracker';

/** A part as the template holds it: `viewChild.required(CfForm)` is exactly this shape. */
export type CfPartRef = Signal<CfPart> | (() => CfPart);

/** An error from the combined summary: the part it belongs to, plus the part's own error. */
export interface CfScreenError extends CfPartError {
  part: string;
}

/** `header.grossWt`, `lines.add[2].fineWt`, `lines.update[0].rate`, `lines.delete[1].id`. */
const MESSAGE_PATH = /^([A-Za-z_$][\w$]*)\.(?:(add|update|delete)\[(\d+)\]\.)?(.+)$/;

/**
 * Optional coordination helper for screen TEMPLATES with several parts (docs/cf-ui-design.md §6a).
 *
 * A plain class, NOT injectable: the template creates it, like FormEngine. Components never see it.
 *   private header = viewChild.required(CfForm);
 *   private lines  = viewChild.required(CfGrid);
 *   protected parts = new CfScreenParts({ header: this.header, lines: this.lines });
 *
 * Parts are read LAZILY (only inside computed() and methods, never in the constructor): when a field
 * initializer runs, viewChild queries have no results yet, and a required query would throw.
 */
export class CfScreenParts<N extends string = string> {
  /** Part names in screen order (F6 order). */
  readonly names: readonly N[];

  constructor(private readonly refs: Readonly<Record<N, CfPartRef>>) {
    this.names = Object.keys(refs) as N[];
  }

  /** The part itself. Only call from computed()/methods/handlers, after the view exists. */
  part(name: N): CfPart {
    return this.refs[name]();
  }

  readonly valid = computed(() => this.names.every((n) => this.part(n).valid()));
  readonly dirty = computed(() => this.names.some((n) => this.part(n).dirty()));

  /** One list for one error summary at the top of the screen, in screen order. */
  readonly errors = computed<readonly CfScreenError[]>(() =>
    this.names.flatMap((part) => this.part(part).errors().map((e) => ({ ...e, part }))),
  );

  /** Reveals errors in EVERY part (not just up to the first invalid one); true when all are valid. */
  submitAll(): boolean {
    return this.names.map((n) => this.part(n).submit()).every(Boolean);
  }

  /**
   * Before submitAll(): resolves typed lookup text part by part, in screen order. Stops at the first part that can't
   * (it has put the cursor there, with its message): Save, Search and F9 go on only when this is true.
   */
  async flushAll(): Promise<boolean> {
    for (const name of this.names) {
      const part = this.part(name);
      if (part.flush && !(await part.flush())) return false;
    }
    return true;
  }

  /** Payload per part: a grid's saveObj(), a form's value(). Send it to ONE endpoint per document. */
  saveObj(): Record<N, unknown> {
    const out = {} as Record<N, unknown>;
    for (const name of this.names) {
      const part = this.part(name);
      out[name] = isGrid(part) ? part.saveObj() : isForm(part) ? part.value() : undefined;
    }
    return out;
  }

  describe(): Record<N, unknown> {
    const out = {} as Record<N, unknown>;
    for (const name of this.names) out[name] = this.part(name).describe();
    return out;
  }

  /** F6: focus the next part (wraps around). `current` = the part that has focus now, or null. */
  focusNext(current: N | null): boolean {
    return this.focusFrom(current, 1);
  }

  /** Shift+F6: focus the previous part (wraps around). */
  focusPrev(current: N | null): boolean {
    return this.focusFrom(current, -1);
  }

  /** Alt+1…9: focus part number `index` (0-based). */
  focusPart(index: number): boolean {
    const name = this.names[index];
    return name ? this.part(name).focusFirst() : false;
  }

  /** After a failed save: the first part with an error gets focus (its first field). */
  focusFirstInvalid(): boolean {
    const name = this.names.find((n) => !this.part(n).valid() || this.part(n).errors().length);
    return name ? this.part(name).focusFirst() : false;
  }

  /**
   * Splits server messages per part. INLINE `field` paths:
   *   header.grossWt         → header gets `grossWt`
   *   lines.add[2].fineWt    → lines gets cellKey(<key of saveObj().add[2]>, 'fineWt')
   * The index is the position in that part's saveObj list AT SAVE TIME: call this before acceptSaved().
   * Anything else (toasts, no field, unknown part, index out of range) goes to `screen`.
   */
  routeMessages(messages: readonly FieldMessage[]): CfRoutedMessages {
    const parts: Record<string, FieldMessage[]> = Object.fromEntries(this.names.map((n) => [n, []]));
    const screen: FieldMessage[] = [];

    for (const msg of messages) {
      const match = msg.displayType === 'INLINE' && msg.field ? MESSAGE_PATH.exec(msg.field) : null;
      const name = match?.[1] as N | undefined;
      if (!match || !name || !this.names.includes(name)) {
        screen.push(msg);
        continue;
      }
      const [, , list, index, field] = match;
      if (!list) {
        parts[name].push({ ...msg, field });
        continue;
      }
      const part = this.part(name);
      const row = isGrid(part) ? part.saveObj()[list as keyof SaveObj<unknown>][Number(index)] : undefined;
      const key = row && isGrid(part) ? part.keyOf(row) : undefined;
      if (key === undefined) screen.push(msg);
      else parts[name].push({ ...msg, field: cellKey(key, field) });
    }
    return { parts, screen };
  }

  private focusFrom(current: N | null, direction: 1 | -1): boolean {
    const count = this.names.length;
    if (!count) return false;
    const start = current === null ? (direction === 1 ? -1 : count) : this.names.indexOf(current);
    // Skip parts that have nothing to focus (e.g. a Detail-mode form), at most one full lap.
    for (let step = 1; step <= count; step++) {
      const name = this.names[(((start + direction * step) % count) + count) % count];
      if (this.part(name).focusFirst()) return true;
    }
    return false;
  }
}

function isGrid(part: CfPart): part is CfGridApi {
  return typeof (part as Partial<CfGridApi>).keyOf === 'function' && 'saveObj' in part;
}

function isForm(part: CfPart): part is CfFormApi {
  return 'value' in part && typeof (part as Partial<CfFormApi>).set === 'function';
}
