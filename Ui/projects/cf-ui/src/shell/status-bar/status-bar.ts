import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { CfKeyHint } from '@cf/ui/actions';
import { CfTextPipe } from '@cf/ui/text';

/**
 * The thin bar under every screen (docs/design-system StatusBar): the keys that work in the focused
 * part, then quiet status text on the right ("Draft saved 10:42"). Build `keys` with keyHints() from
 * the action registry, never by hand, and update them when focus moves between parts.
 */
@Component({
  selector: 'cf-status-bar',
  imports: [CfTextPipe],
  templateUrl: './status-bar.html',
  styleUrl: './status-bar.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { role: 'status' },
})
export class CfStatusBar {
  /** Most-used first; labels are text keys. */
  readonly keys = input<readonly CfKeyHint[]>([]);
  /** Right side: already-resolved texts (they usually carry a time or a count). */
  readonly status = input<readonly string[]>([]);
  /** The design shows 5–6 keys: more would scroll off a counter screen. */
  readonly max = input(6);

  protected readonly shown = computed(() => this.keys().slice(0, this.max()));
}
