import { inject, Injectable } from '@angular/core';
import { CfConfirm, CfMasterCommand, CfMasterCommandContext, CfMasterCommandResult } from '@cf/ui/templates';
import { firstValueFrom } from 'rxjs';
import { ApiService } from '../../../core/services/api.service';
import { MessageService } from '../../../core/services/message.service';
import { TempPasswordPresenter } from './temp-password-dialog/temp-password.presenter';

/**
 * "Reset password" on the staff users master (config command `user.resetPassword`, D14): for a forgotten
 * password, or a first password that was lost. Asks first (the user is signed out everywhere), then shows the
 * temporary password once. The server enforces who may reset whom (an ADMIN not an OWNER, nobody themselves);
 * its refusal is already shown by the API interceptor.
 */
@Injectable()
export class UserResetPasswordCommand implements CfMasterCommand {
  private readonly api = inject(ApiService);
  private readonly messages = inject(MessageService);
  private readonly confirm = inject(CfConfirm);
  private readonly presenter = inject(TempPasswordPresenter);

  async run({ recordKey, record }: CfMasterCommandContext): Promise<CfMasterCommandResult | void> {
    const ok = await this.confirm.ask({
      title: 'USER_RESET_CONFIRM_TITLE', message: 'USER_RESET_CONFIRM_TEXT',
      confirm: 'USER_RESET_PASSWORD', cancel: 'CF_ACTION_CANCEL', danger: true,
    });
    if (!ok) return;

    const login = String(recordKey);
    let password: string | undefined;
    try {
      const res = await firstValueFrom(
        this.api.post<{ temporaryPassword: string }>(`users/${encodeURIComponent(login)}/reset-password`, null),
      );
      password = res.data?.temporaryPassword;
    } catch (error) {
      if (this.messages.wasShown(error)) return; // refused (e.g. USER_OWNER_ONLY): a toast or dialog says why
      throw error;
    }
    if (!password) throw new Error('reset-password: no temporary password in the answer');

    await this.presenter.show({ kind: 'reset', name: String(record['fullName'] ?? login), login, password });
    return { reload: true }; // "must change password" is now set on the record
  }
}
