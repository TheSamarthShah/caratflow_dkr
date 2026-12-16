import { ChangeDetectionStrategy, Component, computed, input, OnInit } from '@angular/core';
import { CfFieldContext } from '@cf/ui/core';
import { CfConfirmChip } from '@cf/ui/editors';
import { MsgPipe } from '../../pipes/msg.pipe';
import { cleanHuid, HUID_LENGTH } from './huid.validator';

/**
 * A domain editor registered by the APP (cf-ui.providers.ts) under the field type 'huid'.
 * It follows the same contract as the built-in editors: one `ctx` input, writes go through ctx.set().
 */
@Component({
  selector: 'app-huid-editor',
  imports: [MsgPipe, CfConfirmChip],
  templateUrl: './huid-editor.html',
  styleUrl: './huid-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HuidEditor implements OnInit {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly maxLength = HUID_LENGTH;
  protected readonly text = computed(() => {
    const v = this.ctx().value();
    return v === null || v === undefined ? '' : String(v);
  });

  /** Opened by typing in a grid cell (or a scanned HUID): start with that text, cleaned like typing. */
  ngOnInit(): void {
    const text = this.ctx().start?.text;
    if (!text) return;
    const clean = cleanHuid(text);
    this.ctx().set(clean === '' ? null : clean);
  }

  protected onInput(event: Event): void {
    const el = event.target as HTMLInputElement;
    const clean = cleanHuid(el.value);
    // If only a stripped character was typed, the value signal doesn't change and the
    // [value] binding would not repaint: write the cleaned text back to the input ourselves.
    if (el.value !== clean) el.value = clean;
    this.ctx().set(clean === '' ? null : clean);
  }
}
