import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { CfFieldContext } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfConfirmChip } from '../confirm-chip/confirm-chip';

/** 'text' (and any custom type stored as text without its own editor). `secret: true` adds a reveal toggle. */
@Component({
  selector: 'cf-text-editor',
  imports: [MatIcon, CfTextPipe, CfConfirmChip],
  templateUrl: './text-editor.html',
  styleUrl: './text-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfTextEditor {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly revealed = signal(false);
  protected readonly inputType = computed(() => (this.ctx().def.secret && !this.revealed() ? 'password' : 'text'));
  protected readonly text = computed(() => {
    const v = this.ctx().value();
    return v === null || v === undefined ? '' : String(v);
  });

  protected onInput(event: Event): void {
    this.ctx().set((event.target as HTMLInputElement).value);
  }
}
