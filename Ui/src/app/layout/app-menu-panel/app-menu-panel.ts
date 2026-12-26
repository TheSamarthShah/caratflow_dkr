import { LocationStrategy, NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, computed, inject, input, signal, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { MessageService } from '../../core/services/message.service';
import { MsgPipe } from '../../shared/pipes/msg.pipe';
import { AppMenuGroup, AppMenuItem, searchMenu } from '../app-menu';
import { AppMenuOpener } from './app-menu-opener';

/** The id the Menu button names in `popovertarget`. */
export const APP_MENU_PANEL_ID = 'app-menu-panel';

/** The browser's ToggleEvent (beforetoggle / toggle); declared here so the handler needs no cast at each use. */
type PopoverToggleEvent = Event & { newState: 'open' | 'closed' };

/**
 * The screen menu: a search box above one column per group (APP_MENU), opened by Alt+M or the Menu button.
 *
 * Popover API: the host element carries `popover="auto"`. The browser then draws it in the TOP LAYER (above
 * every screen, dialog backdrop or z-index, with no overlay library), and closes it by itself on Esc and on
 * a click outside ("light dismiss"). The Menu button opens it with `popovertarget`, which also keeps a click
 * on the button from first light-dismissing and then reopening it. Every way in or out passes through the
 * `beforetoggle` event, so preparing and cleaning up live in one place (onBeforeToggle).
 *
 * Keyboard (WAI-ARIA combobox + listbox): the focus stays in the search box; only the mark moves, and the box
 * points at the marked entry with aria-activedescendant. Entries are real links, so Ctrl+click opens a tab.
 * While open, a modal scope in ScreenActionRegistry hides the screen's shortcuts (F9, F8, Alt+N, ...).
 */
@Component({
  selector: 'app-menu-panel',
  imports: [MatIcon, MsgPipe, NgTemplateOutlet],
  templateUrl: './app-menu-panel.html',
  styleUrl: './app-menu-panel.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    popover: 'auto',
    id: APP_MENU_PANEL_ID,
    'data-cf-part': 'appMenu',
    '(beforetoggle)': 'onBeforeToggle($event)',
    '(toggle)': 'onToggle($event)',
  },
})
export class AppMenuPanel {
  /** The menu this user may open (menuFor). */
  readonly groups = input.required<readonly AppMenuGroup[]>();

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly router = inject(Router);
  private readonly registry = inject(ScreenActionRegistry);
  private readonly messages = inject(MessageService);
  private readonly locationStrategy = inject(LocationStrategy);
  private readonly search = viewChild.required<ElementRef<HTMLInputElement>>('search');

  readonly isOpen = signal(false);
  protected readonly text = signal('');
  /** Link of the marked entry. */
  protected readonly marked = signal<string | null>(null);
  /** Enter found nothing: the line explains that a scanned tag went here, not to the bill. */
  protected readonly noMatch = signal(false);
  /** The screen on view when the panel opened (aria-current). */
  protected readonly currentUrl = signal('');

  /** null while the box is empty (columns), else the ranked hits (one flat list). */
  protected readonly hits = computed(() => searchMenu(
    this.groups(), this.text(), (code) => this.messages.resolve(code).text, (code) => this.messages.resolveEnglish(code)));

  /** What the arrows move through: one column per group, or the hit list as a single column. */
  private readonly columns = computed<readonly (readonly AppMenuItem[])[]>(() => {
    const hits = this.hits();
    return hits ? [hits.map((h) => h.item)] : this.groups().map((g) => g.items);
  });
  private readonly flat = computed(() => this.columns().flat());

  protected readonly markedItem = computed(() => this.flat().find((i) => i.link === this.marked()) ?? null);

  private returnFocus: HTMLElement | null = null;
  private unregister: (() => void) | null = null;

  constructor() {
    // Signed out while open: the panel is destroyed without closing, and its modal scope must go too.
    const detach = inject(AppMenuOpener).attach(this);
    inject(DestroyRef).onDestroy(() => {
      detach();
      this.unregister?.();
    });
  }

  /** Alt+M and the Menu button. */
  toggle(): void {
    if (this.isOpen()) this.close();
    else this.open();
  }

  /** Open with an empty search box, or (Home's type-to-search) with the first typed character(s). */
  open(text = ''): void {
    if (this.isOpen()) return;
    this.host.showPopover(); // fires beforetoggle → prepare(), which empties the box
    const box = this.search().nativeElement;
    if (text) {
      this.setText(text);
      box.value = text; // now, not at the next render: the scanner's next character must land after it
    }
    // At once, not in onToggle (a task later): a scanner may already be typing.
    box.focus();
  }

  close(): void {
    if (this.isOpen()) this.host.hidePopover(); // fires beforetoggle → finish()
  }

  protected onBeforeToggle(event: Event): void {
    if ((event as PopoverToggleEvent).newState === 'open') this.prepare();
    else this.finish();
  }

  /** After the panel is shown: the Menu button opens it through popovertarget, without open(). */
  protected onToggle(event: Event): void {
    if ((event as PopoverToggleEvent).newState === 'open') this.search().nativeElement.focus();
  }

  private prepare(): void {
    if (this.isOpen()) return;
    // The Menu button keeps the focus where it was (mousedown is prevented), so this is e.g. the scan box.
    this.returnFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    this.text.set('');
    this.search().nativeElement.value = ''; // now, not at the next render: fast typing would land behind the last search
    this.noMatch.set(false);
    const url = this.router.url.split(/[?#]/)[0];
    this.currentUrl.set(url);
    const flat = this.flat();
    this.marked.set((flat.find((i) => i.link === url) ?? flat[0])?.link ?? null);
    this.isOpen.set(true);
    this.unregister = this.registry.register(
      // modal: the screen's own shortcuts are unreachable while the panel is open. Alt+M closes it again.
      [{ id: 'appMenu', label: 'MENU_OPEN', shortcut: 'Alt+M', enabled: signal(true), run: () => this.close() }],
      { modal: true },
    );
  }

  /**
   * Called just BEFORE the browser hides the panel (beforetoggle), however it closes: Esc, Alt+M, a click
   * outside or a chosen screen. If the focus is still in the panel (or nowhere), it goes back where it was
   * before: never to the Menu button. A click outside that put the focus on a field leaves it there.
   */
  private finish(): void {
    if (!this.isOpen()) return;
    this.isOpen.set(false);
    this.unregister?.();
    this.unregister = null;
    const active = document.activeElement;
    const lost = !active || active === document.body || this.host.contains(active);
    if (lost && this.returnFocus?.isConnected) this.returnFocus.focus();
    this.returnFocus = null;
  }

  protected onInput(event: Event): void {
    this.setText((event.target as HTMLInputElement).value);
  }

  /** New search text: the mark goes to the best hit, and an old "no screen found" line goes away. */
  private setText(text: string): void {
    this.text.set(text);
    this.noMatch.set(false);
    this.marked.set(this.flat()[0]?.link ?? null);
  }

  protected onKeydown(event: KeyboardEvent): void {
    switch (event.key) {
      case 'ArrowDown':
      case 'ArrowUp':
        this.moveRow(event.key === 'ArrowDown' ? 1 : -1);
        break;
      case 'ArrowLeft':
      case 'ArrowRight':
        if (this.text()) return; // with text, the arrows move the caret
        this.moveColumn(event.key === 'ArrowRight' ? 1 : -1);
        break;
      case 'Enter': {
        const item = this.markedItem();
        if (item) void this.choose(item.link);
        else this.refuseEnter();
        break;
      }
      case 'Escape':
        this.close();
        break;
      default:
        return;
    }
    // Handled here: neither the browser nor ScreenActionRegistry (it skips defaultPrevented keys) acts on it.
    event.preventDefault();
  }

  /** No screen matches (often a scanned tag): stay, select the text so the next typing replaces it, and say so. */
  private refuseEnter(): void {
    this.noMatch.set(true);
    this.search().nativeElement.select();
  }

  private moveRow(step: number): void {
    const flat = this.flat();
    if (!flat.length) return;
    const at = flat.findIndex((i) => i.link === this.marked());
    const next = at < 0 ? 0 : Math.min(flat.length - 1, Math.max(0, at + step));
    this.mark(flat[next].link);
  }

  /** To the same row of the neighbouring column (or its last row, if shorter). */
  private moveColumn(step: number): void {
    const columns = this.columns();
    const col = columns.findIndex((c) => c.some((i) => i.link === this.marked()));
    const target = columns[col + step];
    if (col < 0 || !target?.length) return;
    const row = columns[col].findIndex((i) => i.link === this.marked());
    this.mark(target[Math.min(row, target.length - 1)].link);
  }

  protected mark(link: string): void {
    this.marked.set(link);
    this.noMatch.set(false);
    document.getElementById(this.optionId(link))?.scrollIntoView?.({ block: 'nearest' });
  }

  /**
   * A plain click opens the screen in this tab (through choose, so the focus is put back first).
   * Ctrl/Shift/Meta+click is left to the browser: the href opens a new tab or window.
   */
  protected onClick(event: MouseEvent, link: string): void {
    if (event.button !== 0 || event.ctrlKey || event.shiftKey || event.metaKey || event.altKey) return;
    event.preventDefault();
    void this.choose(link);
  }

  /**
   * Close first, which gives the focus back to the screen; then navigate. If the screen's unsaved-changes
   * guard refuses, the user is back exactly where they were (e.g. the scan box) with nothing else to do.
   */
  private async choose(link: string): Promise<void> {
    this.close();
    await this.router.navigateByUrl(link);
  }

  protected href(link: string): string {
    return this.locationStrategy.prepareExternalUrl(link);
  }

  protected optionId(link: string): string {
    return 'app-menu-opt' + link.replace(/[^a-z0-9]+/gi, '-');
  }
}
