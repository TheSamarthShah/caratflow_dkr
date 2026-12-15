import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { MatIconButton } from '@angular/material/button';
import { MatError, MatFormField, MatHint, MatLabel, MatSuffix } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { CfFieldContext } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfFieldErrorState } from '../field-error-state.directive';

/** 'text' (and any custom type stored as text without its own editor). `secret: true` adds a reveal toggle. */
@Component({
  selector: 'cf-text-editor',
  imports: [MatFormField, MatLabel, MatHint, MatError, MatSuffix, MatInput, MatIconButton, CfTextPipe, CfFieldErrorState],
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
