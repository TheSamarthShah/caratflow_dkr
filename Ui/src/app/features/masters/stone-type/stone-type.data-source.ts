import { Injectable } from '@angular/core';
import { MasterApiDataSource } from '../../../core/data/master-api-data-source';

/** Stone types (`/api/inventory/stone-types`). The default unit and rate prefill a tag's stone line. */
@Injectable()
export class StoneTypeDataSource extends MasterApiDataSource {
  protected readonly endpoint = 'inventory/stone-types';
}
