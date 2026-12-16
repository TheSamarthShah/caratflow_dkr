import { ChangeDetectionStrategy, Component, input, model } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { MatTooltip } from '@angular/material/tooltip';
import { CfTextPipe } from '@cf/ui/text';

/** One module in the nav rail: icon only on screen, the label is its tooltip and aria-label. */
export interface CfRailItem {
  id: string;
  /** Material Symbols name, e.g. 'point_of_sale'. */
  icon: string;
  /** Text key. */
  label: string;
}

/**
 * The app frame (docs/design-system AppShell): a top bar, a nav rail, the screen area and the
 * status bar row. Presentational only: no routing, no services. The app decides what a rail
 * click means by listening to `activeItemChange`.
 *
 * Content slots (content projection, so domain things like branch, fiscal year or rates stay
 * in the app):
 *   <cf-app-shell brand="APP_NAME" [railItems]="modules" [(activeItem)]="module">
 *     <ng-container cfShellContext>…branch / year buttons…</ng-container>
 *     <ng-container cfShellEnd>…rate chips, user…</ng-container>
 *     …the screen…
 *     <cf-status-bar cfShellStatus [keys]="keys()" />
 *   </cf-app-shell>
 */
@Component({
  selector: 'cf-app-shell',
  imports: [MatIcon, MatTooltip, CfTextPipe],
  templateUrl: './app-shell.html',
  styleUrl: './app-shell.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfAppShell {
  /** Text key of the product name beside the brand mark. */
  readonly brand = input.required<string>();
  readonly railItems = input<readonly CfRailItem[]>([]);
  /** Text key naming the rail for screen readers. */
  readonly railLabel = input('CF_SHELL_MODULES');
  /** Two-way: the module that is open. `model()` = an input plus an `activeItemChange` output. */
  readonly activeItem = model<string | null>(null);
}
