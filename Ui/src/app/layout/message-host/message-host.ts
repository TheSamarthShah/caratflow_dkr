import { afterRenderEffect, ChangeDetectionStrategy, Component, ElementRef, inject, untracked, viewChild } from '@angular/core';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { MessageService } from '../../core/services/message.service';
import { NewVersionNotice } from '../../core/services/new-version-notice';
import { MsgPipe } from '../../shared/pipes/msg.pipe';

/**
 * Shows MessageService's toasts and dialog, once for the whole app (in the app root). Native elements instead of
 * MatSnackBar / MatDialog, because this is in the initial bundle:
 * - `popover="manual"` lifts the toasts into the browser's top layer, above an open Material dialog, without taking
 *   the focus.
 * - `<dialog>.showModal()` makes the page behind it inert, and gives the focus back when it closes.
 */
@Component({
  selector: 'app-message-host',
  imports: [MsgPipe],
  templateUrl: './message-host.html',
  styleUrl: './message-host.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MessageHost {
  protected readonly messages = inject(MessageService);
  protected readonly newVersion = inject(NewVersionNotice);
  private readonly actions = inject(ScreenActionRegistry);
  private readonly toastBox = viewChild.required<ElementRef<HTMLElement>>('toastBox');
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private readonly closeButton = viewChild<ElementRef<HTMLButtonElement>>('closeButton');
  private releaseKeys: (() => void) | null = null;
  private lastToast = 0;

  constructor() {
    // afterRenderEffect: runs when a signal it read has changed, but after the template is updated, so the new
    // message and its button are already in the page.
    afterRenderEffect(() => {
      const newest = this.messages.toasts().at(-1)?.id ?? 0;
      const anything = newest > 0 || this.newVersion.shown();
      const box = this.toastBox().nativeElement;
      if (typeof box.showPopover !== 'function') return; // an old browser: a normal fixed box
      if (newest > this.lastToast && box.matches(':popover-open')) box.hidePopover(); // shown again below: on top of a newer dialog
      if (anything && !box.matches(':popover-open')) box.showPopover();
      else if (!anything && box.matches(':popover-open')) box.hidePopover();
      this.lastToast = Math.max(this.lastToast, newest);
    });

    afterRenderEffect(() => {
      const message = this.messages.activeDialog();
      const dialog = this.dialog().nativeElement;
      if (message) {
        if (!dialog.open) dialog.showModal();
        // An empty modal scope: F10 must not save the bill behind this dialog.
        this.releaseKeys ??= untracked(() => this.actions.register([], { modal: true }));
        this.closeButton()?.nativeElement.focus();
      } else {
        untracked(() => this.releaseKeys?.());
        this.releaseKeys = null;
        if (dialog.open) dialog.close();
      }
    });
  }

  /** preventDefault: the browser must not close the element itself, as another message may be waiting. */
  protected close(event: Event): void {
    event.preventDefault();
    this.messages.closeDialog();
  }
}
