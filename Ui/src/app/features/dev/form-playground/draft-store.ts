import { Mode } from '@cf/ui/core';

/** An unsaved screen, kept in the browser so a reload or crash at the counter loses nothing. */
export interface ScreenDraft {
  version: 1;
  savedAt: string; // ISO instant, display only
  mode: Mode;
  /** What the screen started from (for Edit: the server record), per part. */
  base: Record<string, Record<string, unknown>>;
  /** The edited values, per part (secret fields never included). */
  values: Record<string, Record<string, unknown>>;
}

/**
 * localStorage wrapper that never throws: storage can be full, disabled (private mode, policy) or
 * hold a corrupt/old entry. A broken draft must never block the screen, so every failure = "no draft".
 */
export class DraftStore {
  constructor(
    private readonly key: string,
    private readonly storage: Pick<Storage, 'getItem' | 'setItem' | 'removeItem'> | null = safeLocalStorage(),
  ) {}

  load(): ScreenDraft | null {
    try {
      const raw = this.storage?.getItem(this.key);
      if (!raw) return null;
      const draft = JSON.parse(raw) as Partial<ScreenDraft>;
      return draft.version === 1 && draft.mode && draft.values && draft.base ? (draft as ScreenDraft) : null;
    } catch {
      return null;
    }
  }

  /** false when the browser refused (quota, disabled storage). */
  save(draft: ScreenDraft): boolean {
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

function safeLocalStorage(): Storage | null {
  try {
    return typeof localStorage === 'undefined' ? null : localStorage; // even reading it can throw (blocked cookies)
  } catch {
    return null;
  }
}
