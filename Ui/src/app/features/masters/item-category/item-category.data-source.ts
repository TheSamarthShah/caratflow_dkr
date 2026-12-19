import { Injectable } from '@angular/core';
import { MasterApiDataSource } from '../../../core/data/master-api-data-source';

/**
 * Item categories (`/api/inventory/categories`). The prefix is upper-cased by the server; `inUse` is
 * display-only (it locks the metal once a tag uses the category).
 */
@Injectable()
export class ItemCategoryDataSource extends MasterApiDataSource {
  protected readonly endpoint = 'inventory/categories';

  protected override toServer(row: Record<string, unknown>): Record<string, unknown> {
    const rest = { ...row };
    delete rest['inUse'];
    return rest;
  }
}
