import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { MatIcon } from '@angular/material/icon';

export type CfBannerKind = 'error' | 'info';

/**
 * An in-page message strip (docs/design-system Feedback): `error` for the error summary,
 * `info` for "Unsaved bill found · Restore / Discard". Never for validation pop-ups (no dialogs)
 * and never as a toast. Body and buttons come in by content projection:
 *
 *   <cf-banner kind="info" icon="history" [heading]="'DRAFT_FOUND' | msg">
 *     from 10:42, 3 lines
 *     <ng-container cfBannerActions>…Restore / Discard buttons…</ng-container>
 *   </cf-banner>
 */
@Component({
  selector: 'cf-banner',
  imports: [MatIcon],
  templateUrl: './banner.html',
  styleUrl: './banner.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  // An error banner interrupts the screen reader; an info banner waits its turn.
  host: { '[attr.role]': "kind() === 'error' ? 'alert' : 'status'" },
})
export class CfBanner {
  readonly kind = input<CfBannerKind>('info');
  /** Material Symbols name; defaults to `error` / `info`. */
  readonly icon = input<string | null>(null);
  /** Already-resolved text (it usually carries a count or a time). */
  readonly heading = input<string | null>(null);

  protected readonly iconName = computed(() => this.icon() ?? (this.kind() === 'error' ? 'error' : 'info'));
}
