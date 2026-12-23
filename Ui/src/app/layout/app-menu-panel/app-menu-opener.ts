import { Injectable } from '@angular/core';

/** What the opener needs from the panel. */
export interface OpenableMenu {
  open(text?: string): void;
}

/**
 * Lets a screen open the menu panel that lives in the app frame (AppLayout), e.g. Home's type-to-search.
 * The panel attaches itself while it exists (only while signed in); open() does nothing otherwise.
 */
@Injectable({ providedIn: 'root' })
export class AppMenuOpener {
  private panel: OpenableMenu | null = null;

  /** Returns the detach function. */
  attach(panel: OpenableMenu): () => void {
    this.panel = panel;
    return () => {
      if (this.panel === panel) this.panel = null;
    };
  }

  /** Open the panel, its search box starting with `text`. False if there is no panel to open. */
  open(text = ''): boolean {
    if (!this.panel) return false;
    this.panel.open(text);
    return true;
  }
}
