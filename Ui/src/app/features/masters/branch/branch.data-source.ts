import { Injectable } from '@angular/core';
import { MasterApiDataSource } from '../../../core/data/master-api-data-source';

/**
 * Branch master (`/api/branches`, D18). The server keeps code and state as stored once the branch exists, and refuses a
 * GSTIN of another state, a taken prefix, a prefix change after the year's first bill and a deactivation that would
 * strand stock, held bills or users. `isDefault` is display-only.
 */
@Injectable()
export class BranchDataSource extends MasterApiDataSource {
  protected readonly endpoint = 'branches';

  protected override toServer(row: Record<string, unknown>): Record<string, unknown> {
    const rest = { ...row };
    delete rest['isDefault'];
    return rest;
  }
}
