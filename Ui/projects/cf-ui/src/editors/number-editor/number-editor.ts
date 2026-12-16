import { ChangeDetectionStrategy, Component, computed, input, linkedSignal, OnInit, signal } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { CfFieldContext, parseNumberInput, valuesEqual } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfConfirmChip } from '../confirm-chip/confirm-chip';
import { formatNumberValue, rawNumberText } from './number-format';

// Re-exported for existing imports; the helpers live apart so formatters don't pull this component in.
export { formatNumberValue, rawNumberText };

/** Does the typed text mean the stored value? ('10.' means 10, '1,000' means 1000.) */
function textMeans(text: string, value: unknown): boolean {
  const parsed = parseNumberInput(text);
  return parsed.ok ? valuesEqual(parsed.value, value) : text === value;
}

/**
 * 'number' (and custom types stored as numbers without their own editor).
 *
 * type="text" + inputmode="decimal": a numeric keypad on touch screens, but no browser
 * number spinner, no wheel-scroll changes, and Indian grouping can be typed or pasted.
 * While focused the user sees and edits the RAW text; on blur it shows formatted (12,34,567.890).
 * Focus selects everything, so typing replaces the old value (fast re-entry at the counter).
 * Units (`prefix` ₹, `suffix` g / %) are affixes in forms only, never part of the value.
 */
@Component({
  selector: 'cf-number-editor',
  imports: [MatIcon, CfTextPipe, CfConfirmChip],
  templateUrl: './number-editor.html',
  styleUrl: './number-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfNumberEditor implements OnInit {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly focused = signal(false);

  /**
   * The text being typed. `linkedSignal` is a writable signal that RECOMPUTES when its source changes.
   * When the new value is what the text already means (our own write: '10.' → 10) the typed text is kept,
   * so the cursor never jumps. When someone else wrote it (scale, AI, calculation) the text follows the value.
   */
  protected readonly draft = linkedSignal<unknown, string>({
    source: () => this.ctx().value(),
    computation: (value, previous) => (previous && textMeans(previous.value, value) ? previous.value : rawNumberText(value)),
  });

  protected readonly display = computed(() =>
    this.focused() ? this.draft() : formatNumberValue(this.ctx().value(), this.ctx().def.scale),
  );

  /** Opened by typing in a grid cell: the typed text replaces the value (the engine normalizes it). */
  ngOnInit(): void {
    const text = this.ctx().start?.text;
    if (!text) return;
    this.draft.set(text);
    this.ctx().set(text);
  }

  protected onFocus(event: FocusEvent): void {
    const el = event.target as HTMLInputElement;
    this.focused.set(true);
    // Set the raw text now (not on the next render) so select() selects the right text.
    el.value = this.draft();
    el.select();
  }

  protected onInput(event: Event): void {
    const text = (event.target as HTMLInputElement).value;
    this.draft.set(text);
    this.ctx().set(text); // the engine normalizes ('1,0.5' → 10.5) and recalculates live
  }

  protected onBlur(): void {
    this.focused.set(false);
    this.ctx().touch();
  }
}
