import { ChangeDetectionStrategy, Component, computed, input, OnInit } from '@angular/core';
import { CfFieldContext } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfConfirmChip } from '../confirm-chip/confirm-chip';

/** 'textarea'. Enter types a new line here (cf-form leaves it alone); Tab leaves the field. */
@Component({
  selector: 'cf-textarea-editor',
  imports: [CfTextPipe, CfConfirmChip],
  templateUrl: './textarea-editor.html',
  styleUrl: './textarea-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfTextareaEditor implements OnInit {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly text = computed(() => {
    const v = this.ctx().value();
    return v === null || v === undefined ? '' : String(v);
  });

  /** Opened by typing in a grid cell: start with the typed text, not the stored value. */
  ngOnInit(): void {
    const text = this.ctx().start?.text;
    if (text) this.ctx().set(text);
  }

  protected onInput(event: Event): void {
    this.ctx().set((event.target as HTMLTextAreaElement).value);
  }
}
