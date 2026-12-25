import { Injectable, signal } from '@angular/core';

/**
 * A screen's code could not be loaded, usually because a new version was installed while this tab was open (the old
 * chunk files are gone from the server). The user is told so, with a Reload button (message host), and the app NEVER
 * reloads by itself: a half-made bill may be on the screen, and only the user knows when it is safe to leave it.
 */
@Injectable({ providedIn: 'root' })
export class NewVersionNotice {
  readonly shown = signal(false);

  /** True when `error` is a failed load of a lazy chunk; the notice is then shown (once, however often it happens). */
  report(error: unknown): boolean {
    if (!isChunkLoadError(error)) return false;
    this.shown.set(true);
    return true;
  }

  dismiss(): void {
    this.shown.set(false);
  }

  /** Only ever called from the Reload button. */
  reload(): void {
    location.reload();
  }
}

// What the browsers and bundlers say when a dynamic import() fails: Chrome/Edge, Firefox, Safari, webpack.
const CHUNK_FAILED = [
  /failed to fetch dynamically imported module/i,
  /error loading dynamically imported module/i,
  /importing a module script failed/i,
  /loading chunk [\w-]+ failed/i,
];

export function isChunkLoadError(error: unknown): boolean {
  if (!error || typeof error !== 'object') return false;
  const { name, message } = error as { name?: unknown; message?: unknown };
  if (name === 'ChunkLoadError') return true;
  return typeof message === 'string' && CHUNK_FAILED.some((pattern) => pattern.test(message));
}
