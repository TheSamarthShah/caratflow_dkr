import { EntityDef, Mode } from '@cf/ui/core';

/**
 * An unsaved screen kept in the browser, so a reload or crash at the counter loses nothing.
 * `T` is the per-screen shape: one record for a master, `{ header, lines }` for a multi-part screen.
 */
export interface CfDraft<T = Record<string, unknown>> {
  version: 1;
  savedAt: string; // ISO instant, display only
  mode: Mode;
  /** What the screen started from. For Edit: the server record, with the rowVersion it was loaded at,
   *  so a stale draft fails with a conflict on save instead of overwriting newer data. */
  base: T;
  /** The edited values (secret fields never included: see withoutSecrets). */
  values: T;
}

type DraftStorage = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>;

/**
 * localStorage wrapper that never throws: storage can be full, disabled (private mode, policy) or hold a
 * corrupt or old entry. A broken draft must never block the screen, so every failure means "no draft".
 */
export class DraftStore<T = Record<string, unknown>> {
  constructor(
    private readonly key: string,
    private readonly storage: DraftStorage | null = safeLocalStorage(),
  ) {}

  load(): CfDraft<T> | null {
    try {
      const raw = this.storage?.getItem(this.key);
      if (!raw) return null;
      const draft = JSON.parse(raw) as Partial<CfDraft<T>>;
      return draft.version === 1 && draft.mode && draft.values && draft.base ? (draft as CfDraft<T>) : null;
    } catch {
      return null;
    }
  }

  /** false when the browser refused (quota, disabled storage). */
  save(draft: CfDraft<T>): boolean {
    try {
      this.storage?.setItem(this.key, JSON.stringify(draft));
      return !!this.storage;
    } catch {
      return false;
    }
  }

  clear(): void {
    try {
      this.storage?.removeItem(this.key);
    } catch {
      // nothing to do: an unreadable store has no draft either
    }
  }
}

/**
 * Draft key: `cf.draft.{scope}.{screenId}.{recordKey|new}`. The scope (client + user, from CF_DRAFT_SCOPE)
 * keeps two cashiers on one counter PC apart. Returns null without a scope: then drafts are off.
 */
export function draftKey(scope: string | null, screenId: string, recordKey: unknown): string | null {
  if (!scope) return null;
  const record = recordKey === null || recordKey === undefined || recordKey === '' ? 'new' : String(recordKey);
  return `cf.draft.${scope}.${screenId}.${record}`;
}

/** Removes every draft of one scope, e.g. on logout. */
export function clearDrafts(scope: string, storage: (DraftStorage & Pick<Storage, 'key' | 'length'>) | null = safeLocalStorage()): void {
  try {
    if (!storage) return;
    const prefix = `cf.draft.${scope}.`;
    const keys: string[] = [];
    for (let i = 0; i < storage.length; i++) {
      const k = storage.key(i);
      if (k?.startsWith(prefix)) keys.push(k);
    }
    keys.forEach((k) => storage.removeItem(k));
  } catch {
    // a blocked store holds no drafts we could remove
  }
}

/** A copy of `value` without the entity's secret fields: anyone at this PC can read localStorage. */
export function withoutSecrets<T extends Record<string, unknown>>(entity: EntityDef, value: T): Partial<T> {
  const secret = new Set(entity.fields.filter((f) => f.secret).map((f) => f.name));
  return Object.fromEntries(Object.entries(value).filter(([k]) => !secret.has(k))) as Partial<T>;
}

function safeLocalStorage(): Storage | null {
  try {
    return typeof localStorage === 'undefined' ? null : localStorage; // even reading it can throw (blocked cookies)
  } catch {
    return null;
  }
}
