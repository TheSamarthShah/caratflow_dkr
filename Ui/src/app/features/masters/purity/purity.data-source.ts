import { Injectable } from '@angular/core';
import { MasterApiDataSource } from '../../../core/data/master-api-data-source';

/**
 * Metal purities (`/api/purities`). `inUse` (a tag uses this purity) is display-only: it locks touch and metal on
 * the form, and the server refuses a change to them on its own (PURITY_IN_USE, migration 110).
 */
@Injectable()
export class PurityDataSource extends MasterApiDataSource {
  protected readonly endpoint = 'purities';

  protected override toServer(row: Record<string, unknown>): Record<string, unknown> {
    const rest = { ...row };
    delete rest['inUse'];
    return rest;
  }
}
