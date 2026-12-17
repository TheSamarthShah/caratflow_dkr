import { inject, Injectable } from '@angular/core';
import { SaveObj } from '@cf/ui/core';
import { MasterApiDataSource } from '../../../core/data/master-api-data-source';
import { TempPasswordPresenter } from './temp-password-dialog/temp-password.presenter';

type Row = Record<string, unknown>;

/** Display-only fields: the server owns them (branch name, the control-DB login state). */
const READ_ONLY = ['branchName', 'hasLogin', 'mustChangePassword', 'lastLoginAt'];

/**
 * Staff users master (`/api/users`, D14). Adding a user creates their login with a temporary password; the
 * save answers with it once and it is shown right away, so the owner can hand it over. The user chooses their
 * own password at the first sign-in. No password is ever sent TO the server from this screen.
 */
@Injectable()
export class UserDataSource extends MasterApiDataSource {
  protected readonly endpoint = 'users';
  private readonly presenter = inject(TempPasswordPresenter);

  protected override toServer(row: Row): Row {
    const rest = { ...row };
    for (const field of READ_ONLY) delete rest[field];
    return rest;
  }

  protected override async afterSave(data: Row | undefined, changes: SaveObj<Row>): Promise<void> {
    const password = data?.['temporaryPassword'];
    if (typeof password !== 'string') return;
    const added = changes.add[0] ?? {};
    const login = String((data?.['insertedKeys'] as unknown[] | undefined)?.[0] ?? added['id'] ?? '');
    await this.presenter.show({ kind: 'created', name: String(added['fullName'] ?? login), login, password });
  }
}
