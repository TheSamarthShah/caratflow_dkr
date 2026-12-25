import { Component, computed, DestroyRef, inject, signal, viewChild } from '@angular/core';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { Decimal, FieldMessage } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfStatusBar } from '@cf/ui/shell';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { SummaryApi, SummarySettingsData } from '../summary-api';
import { SUMMARY_SETTINGS, SUMMARY_SETTINGS_LAYOUT } from './summary-settings.defs';

type Row = Record<string, unknown>;

export const SETTINGS_KEYS = { save: 'F9' };

const typed = (v: unknown): string | null => (typeof v === 'string' && v.trim() ? v.trim() : null);

/**
 * When the summary comes and whether it goes to the owner's phone (D23, summary.settings: OWNER), for this branch. It says in
 * plain words what leaves the shop when sending is on, and that a missing message means something is wrong.
 */
@Component({
  selector: 'app-summary-settings',
  imports: [CfBanner, CfForm, CfStatusBar, MsgPipe],
  templateUrl: './summary-settings.html',
  styleUrl: './summary-settings.scss',
})
export class SummarySettings {
  private readonly api = inject(SummaryApi);
  private readonly messages = inject(MessageService);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = SETTINGS_KEYS;
  readonly branch = inject(SessionService).session()?.branchName ?? '';
  readonly entity = SUMMARY_SETTINGS;
  readonly layout = SUMMARY_SETTINGS_LAYOUT;

  readonly stored = signal<SummarySettingsData | null>(null);
  readonly initial = signal<Row>({});
  readonly value = signal<Row>({});
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly saved = signal(false);
  readonly formMessages = signal<readonly FieldMessage[]>([]);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['save']));
  private readonly form = viewChild<CfForm>('form');

  constructor() {
    this.registry.register([
      { id: 'save', label: 'ACTION_SAVE', shortcut: this.keys.save, enabled: computed(() => !this.busy() && !!this.stored()), run: () => this.save() },
    ], { destroyRef: inject(DestroyRef) });
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      this.show(await this.api.settings());
    } catch (error) {
      this.fail(error, 'SUMMARY_LOAD_FAILED');
    }
  }

  private show(data: SummarySettingsData): void {
    this.stored.set(data);
    this.initial.set({ sendAt: data.sendAt, discountLimit: data.discountLimit, sendOn: data.sendOn, phone: data.phone, phoneAgain: null });
  }

  private async save(): Promise<void> {
    const form = this.form();
    if (form && (!(await form.flush()) || !form.submit())) return void form.focusFirstError();
    const v = this.value();
    this.busy.set(true);
    this.saved.set(false);
    this.error.set(null);
    this.formMessages.set([]);
    try {
      this.show(await this.api.saveSettings({
        sendAt: typed(v['sendAt']), discountLimit: Decimal.from(v['discountLimit'])?.toString(2) ?? null, sendOn: v['sendOn'] === true,
        phone: typed(v['phone']), phoneAgain: typed(v['phoneAgain']), rowVersion: this.stored()!.rowVersion,
      }));
      this.saved.set(true);
    } catch (error) {
      this.fail(error, 'SUMMARY_SAVE_UNKNOWN');
    } finally {
      this.busy.set(false);
    }
  }

  private fail(error: unknown, noAnswer: string): void {
    const failure = failureOf(error);
    if (failure.unknown) return void this.error.set(serverErrorText(failure) ?? this.text(noAnswer));
    const atField = failure.messages.filter((m) => m.displayType === 'INLINE' && m.field);
    this.formMessages.set(atField);
    const rest = failure.messages.filter((m) => !atField.includes(m));
    if (rest.length) this.error.set(rest.map((m) => m.text).join(' '));
  }

  private text(code: string): string {
    return this.messages.resolve(code).text;
  }
}
