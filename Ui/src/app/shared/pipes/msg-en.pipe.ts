import { Pipe, PipeTransform, inject } from '@angular/core';
import { MessageService } from '../../core/services/message.service';

/**
 * {{ 'PRINT_DATE' | msgEn }}: a text in English whatever language the screen has. Only for what goes on paper (printed
 * bills, estimates, stock-count results, the day close): a print is a business record that the customer, the CA and the
 * GST officer read the same way (D9). The screen around it uses `msg`.
 */
@Pipe({
  name: 'msgEn',
  pure: false, // re-runs when the English texts arrive (the first load can come after the page)
})
export class MsgEnPipe implements PipeTransform {
  private readonly messages = inject(MessageService);

  transform(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolveEnglish(code, params);
  }
}
