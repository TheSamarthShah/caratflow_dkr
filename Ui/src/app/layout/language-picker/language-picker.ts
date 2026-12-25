import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { LANGUAGES, MessageService } from '../../core/services/message.service';
import { MsgPipe } from '../../shared/pipes/msg.pipe';

/**
 * The language of the screen: English, हिन्दी, ગુજરાતી, each written in its own script. `buttons` on the sign-in form
 * (three big targets, before anyone can read the screen), `select` in the top bar (little room). Changing it swaps the
 * texts in place: no reload, so a half-made bill and the focus stay where they are. Remembered per browser.
 */
@Component({
  selector: 'app-language-picker',
  imports: [MsgPipe],
  templateUrl: './language-picker.html',
  styleUrl: './language-picker.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LanguagePicker {
  readonly look = input<'buttons' | 'select'>('select');
  protected readonly messages = inject(MessageService);
  protected readonly languages = LANGUAGES;

  protected choose(lang: string): void {
    if (lang !== this.messages.currentLang()) void this.messages.setLanguage(lang);
  }

  protected value(event: Event): string {
    return (event.target as HTMLSelectElement).value;
  }
}
