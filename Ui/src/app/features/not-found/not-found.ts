import { afterNextRender, Component, ElementRef, inject, viewChild } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { MsgPipe } from '../../shared/pipes/msg.pipe';

/**
 * "This page doesn't exist", inside the app frame: an unknown address (or an unregistered JSON screen id) says so
 * instead of silently going home. The cursor waits on the link home, so Enter goes there.
 */
@Component({
  selector: 'app-not-found',
  imports: [RouterLink, MsgPipe],
  templateUrl: './not-found.html',
  styleUrl: './not-found.scss',
})
export class NotFound {
  /** The address the user asked for, shown so a typo is easy to spot. */
  protected readonly path = inject(Router).url;
  private readonly home = viewChild.required<ElementRef<HTMLAnchorElement>>('home');

  constructor() {
    afterNextRender(() => this.home().nativeElement.focus());
  }
}
