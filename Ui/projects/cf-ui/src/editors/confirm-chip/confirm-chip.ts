import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { CfFieldContext, MachineSource } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';

const ICON: Record<MachineSource, string> = { ai: 'auto_awesome', scale: 'scale', barcode: 'barcode_scanner' };
const LABEL: Record<MachineSource, string> = { ai: 'CF_SOURCE_AI', scale: 'CF_SOURCE_SCALE', barcode: 'CF_SOURCE_BARCODE' };
const TITLE: Record<MachineSource, string> = { ai: 'CF_AI_FILLED', scale: 'CF_SCALE_FILLED', barcode: 'CF_BARCODE_FILLED' };

/**
 * The `cf-confirm` chip inside a field's box: names where a machine-filled value came from
 * (Scale ✓, AI ✓, Barcode ✓). A click confirms it; Enter in the field does the same (cf-form).
 * Renders nothing when the value has no marker, so every framed editor can include it unconditionally.
 */
@Component({
  selector: 'cf-confirm-chip',
  imports: [MatIcon, CfTextPipe],
  templateUrl: './confirm-chip.html',
  styleUrl: './confirm-chip.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfConfirmChip {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly source = computed(() => this.ctx().marker?.() ?? null);
  protected readonly icon = ICON;
  protected readonly label = LABEL;
  protected readonly title = TITLE;
}
