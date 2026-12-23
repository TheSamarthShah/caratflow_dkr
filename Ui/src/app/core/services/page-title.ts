import { computed, effect, inject, Injectable, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterStateSnapshot, TitleStrategy } from '@angular/router';
import { MessageService } from './message.service';

/**
 * The browser tab's title: "Bill · CaratFlow".
 *
 * TitleStrategy is Angular's hook that builds the page title after each navigation. Routes give a message KEY as
 * their `title` (or a resolver that returns one, e.g. a JSON screen's own title); this strategy turns it into text
 * through MessageService, so the title follows the user's language. A screen may put its own text in front for as
 * long as it lives (the bill shows its invoice number): `show(owner, text)` / `clear(owner)`.
 *
 * Everything is a signal and one effect writes the title, so the result does not depend on the order in which the
 * navigation ends and the screen's signals change (the bill keeps ONE component from /bill/new to /bill/42).
 */
@Injectable({ providedIn: 'root' })
export class PageTitle extends TitleStrategy {
  private readonly title = inject(Title);
  private readonly messages = inject(MessageService);
  /** index.html's <title>: the app name until the texts have loaded (offline first start). */
  private readonly fallbackName = this.title.getTitle();

  private readonly routeKey = signal<string | null>(null);
  private readonly screenText = signal<{ owner: object; text: string } | null>(null);

  /** The title as it should read now. */
  readonly text = computed(() => {
    const app = this.textOf('APP_NAME') ?? this.fallbackName;
    const key = this.routeKey();
    const page = this.screenText()?.text ?? (key ? this.textOf(key) : null);
    return page ? `${page} · ${app}` : app;
  });

  constructor() {
    super();
    effect(() => this.title.setTitle(this.text()));
  }

  /** Called by the router after every navigation; buildTitle() reads the deepest route's (resolved) `title`. */
  override updateTitle(snapshot: RouterStateSnapshot): void {
    this.routeKey.set(this.buildTitle(snapshot) || null);
  }

  /** A screen's own page text (replaces the route's), e.g. "Bill CF/25-26/0042". null = back to the route's. */
  show(owner: object, text: string | null): void {
    if (text) this.screenText.set({ owner, text });
    else this.clear(owner);
  }

  /** Drops the screen's text, but only if it is still that screen's (another screen may have set its own since). */
  clear(owner: object): void {
    if (this.screenText()?.owner === owner) this.screenText.set(null);
  }

  /** The text for a key, or null while it is unknown (the dictionary echoes an unknown code back). */
  private textOf(key: string): string | null {
    const text = this.messages.resolve(key).text;
    return text && text !== key ? text : null;
  }
}
