import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfBanner } from '../banner/banner';

/**
 * What the summary needs from an error. CfPartError and CfScreenError (from CfScreenParts.errors())
 * already have this shape; `context` is optional text before the label, e.g. "Line 4".
 */
export interface CfErrorItem {
  label: string;
  text: string;
  context?: string;
}

/**
 * One error summary per screen (docs/design-system Feedback): a counted title, then every problem
 * as "Context · Field: message". Each item is a button: Enter or a click emits `jump` with the item
 * itself, and the TEMPLATE moves focus (it knows the parts: `lines.focusCell(e.rowKey, e.field)`).
 * Shows only what it is given: the template passes errors after a save attempt, client and server
 * errors from every part, plus screen-level `messages` that belong to no field.
 */
@Component({
  selector: 'cf-error-summary',
  imports: [CfBanner, CfTextPipe],
  templateUrl: './error-summary.html',
  styleUrl: './error-summary.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfErrorSummary<T extends CfErrorItem = CfErrorItem> {
  readonly errors = input<readonly T[]>([]);
  /** Already-resolved texts that belong to no field (a toast-type server message, a concurrency conflict). */
  readonly messages = input<readonly string[]>([]);
  /** Text key of the title; gets `{ count }`. */
  readonly heading = input('CF_ERRORS_TITLE');
  readonly jump = output<T>();

  protected readonly count = computed(() => this.errors().length + this.messages().length);
}
