import { Pipe, PipeTransform, inject } from '@angular/core';
import { MessageService } from '../../core/services/message.service';

@Pipe({
  name: 'msg',
  standalone: true,
  pure: false, // Re-evaluates automatically when currentLang signal changes
})
export class MsgPipe implements PipeTransform {
  private readonly messageService = inject(MessageService);

  transform(code: string, params?: Record<string, unknown>): string {
    return this.messageService.resolve(code, params).text;
  }
}