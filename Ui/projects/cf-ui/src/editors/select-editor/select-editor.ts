import { ChangeDetectionStrategy, Component, computed, effect, input, untracked, viewChild } from '@angular/core';
import { ErrorStateMatcher, MatOption } from '@angular/material/core';
import { MatSelect, MatSelectChange } from '@angular/material/select';
import { CfFieldContext, storageOf } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfConfirmChip } from '../confirm-chip/confirm-chip';
import { injectOptions, startWithOption } from '../options';

let nextId = 0;

/**
 * 'select' and 'multiselect'. Options are static or loaded from a named source.
 * Keyboard (cf-form): Enter on a CLOSED select moves to the next field; Alt+↓ (or click) opens it;
 * arrows on a closed single select change the value in place.
 *
 * mat-select is used WITHOUT mat-form-field (cf-form draws the label and the error line), so the two
 * things mat-form-field used to drive are wired here: aria-invalid (through the select's errorState)
 * and aria-describedby (pointing at cf-form's hint/error line).
 */
@Component({
  selector: 'cf-select-editor',
  imports: [MatSelect, MatOption, CfTextPipe, CfConfirmChip],
  templateUrl: './select-editor.html',
  styleUrl: './select-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfSelectEditor {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly selectId = `cf-select-${nextId++}`;
  protected readonly options = injectOptions(this.ctx);
  protected readonly multiple = computed(() => storageOf(this.ctx().def) === 'array');
  protected readonly selected = computed(() => {
    const v = this.ctx().value();
    return this.multiple() ? (Array.isArray(v) ? v : []) : (v ?? null);
  });

  /** errorState answers from the engine's error (no Forms module, so no NgControl to ask). */
  protected readonly errorMatcher: ErrorStateMatcher = { isErrorState: () => !!this.ctx().error() };
  private readonly select = viewChild.required(MatSelect);

  constructor() {
    startWithOption(this.ctx, this.options); // opened by typing in a grid cell (single select only)
    effect(() => {
      const ctx = this.ctx();
      ctx.error(); // dependency: re-evaluate errorState when the error appears or clears
      const select = this.select();
      untracked(() => {
        select.updateErrorState();
        if (ctx.ids) select.setDescribedByIds([ctx.ids.message]);
      });
    });
  }

  protected onChange(event: MatSelectChange): void {
    this.ctx().set(event.value);
  }

  protected onOpenedChange(open: boolean): void {
    if (!open) this.ctx().touch();
  }
}
