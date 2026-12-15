import { Directive, effect, inject, input, untracked } from '@angular/core';
import { ErrorStateMatcher } from '@angular/material/core';
import { MatFormFieldControl } from '@angular/material/form-field';
import { CfFieldContext } from '@cf/ui/core';

/** The parts of MatInput / MatSelect this directive drives. */
interface ErrorStateControl {
  errorStateMatcher: ErrorStateMatcher;
  updateErrorState(): void;
}

/**
 * Connects a field's engine error to Material's error display, with no Forms module.
 *
 * Material shows <mat-error> when the control's `errorState` is true. Normally the control
 * recomputes that in ngDoCheck, but ONLY when an NgControl (FormControl/ngModel) is attached.
 * We have none (signals only), so this directive:
 *   1. installs a per-field ErrorStateMatcher that answers from `ctx.error()`, and
 *   2. re-runs the matcher whenever `ctx.error()` changes (an `effect`).
 * The engine already decides WHEN to show an error (after touch or submit; server errors always).
 *
 * Usage: <input matInput [cfFieldErrorState]="ctx()" …>   (also on mat-select)
 */
@Directive({ selector: '[cfFieldErrorState]' })
export class CfFieldErrorState {
  readonly cfFieldErrorState = input.required<CfFieldContext>();

  // MatInput and MatSelect both provide themselves as MatFormFieldControl. `self` = only from this element.
  private readonly control = inject(MatFormFieldControl, { self: true }) as unknown as ErrorStateControl;

  constructor() {
    this.control.errorStateMatcher = { isErrorState: () => !!this.cfFieldErrorState().error() };
    effect(() => {
      this.cfFieldErrorState().error(); // dependency
      untracked(() => this.control.updateErrorState());
    });
  }
}
