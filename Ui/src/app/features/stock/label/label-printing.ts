import { inject, Injectable } from '@angular/core';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { MessageService } from '../../../core/services/message.service';
import { LabelApi, LabelItem, LabelPrintAnswer } from './label-api';
import { LabelPrintService } from './label-print.service';

/**
 * `printed`: the dialog was opened. `meanwhile`: someone printed since we looked; ask again with the new number.
 * `failed` with `maybeCounted`: no answer, so the server may have counted the labels all the same.
 */
export type LabelOutcome =
  | { kind: 'printed'; answer: LabelPrintAnswer }
  | { kind: 'meanwhile' | 'failed'; text: string; maybeCounted: boolean };

/** Counting and printing in the right order, for the tag page and the stock list: nothing prints without an answer (D26). */
@Injectable({ providedIn: 'root' })
export class LabelPrinting {
  private readonly api = inject(LabelApi);
  private readonly printer = inject(LabelPrintService);
  private readonly messages = inject(MessageService);

  /** @param stillWanted asked when the answer is here: false (another screen is open by now) opens no dialog. */
  async print(items: readonly LabelItem[], stillWanted: () => boolean): Promise<LabelOutcome> {
    let answer: LabelPrintAnswer;
    try {
      answer = await this.api.print(items);
    } catch (error) {
      const text = this.failureText(error, 'LABEL_NO_ANSWER');
      const failure = failureOf(error);
      const meanwhile = failure.messages.some((m) => m.code === 'LABEL_PRINTED_MEANWHILE');
      return { kind: meanwhile ? 'meanwhile' : 'failed', text, maybeCounted: failure.unknown };
    }
    if (stillWanted()) await this.printer.print(answer);
    return { kind: 'printed', answer };
  }

  failureText(error: unknown, noAnswer: string): string {
    const failure = failureOf(error);
    return failure.unknown || !failure.messages.length
      ? [serverErrorText(failure), this.messages.resolve(noAnswer).text].filter(Boolean).join(' ')
      : failure.messages.map((m) => m.text).join(' ');
  }
}
