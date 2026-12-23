import { Injectable, inject } from '@angular/core';
import { SaveObj } from '@cf/ui/core';
import { MasterApiDataSource } from '../../../core/data/master-api-data-source';
import { TodayRates } from '../../../core/rates/today-rates';

/**
 * Daily rates (`/api/rates`). Add-only (D12): the screen never sends an update, and the server refuses one.
 * Only the five input fields go to the server; the purity's code and name (filled by the lookup) and the
 * audit fields are display-only. A blank "effective from" means "now" on the SERVER's clock.
 */
@Injectable()
export class RateDataSource extends MasterApiDataSource {
  protected readonly endpoint = 'rates';
  private readonly todayRates = inject(TodayRates);

  /** A new rate: the top bar shows it at once. Not awaited: the save is done, the chips catch up by themselves. */
  protected override async afterSave(_data: Record<string, unknown> | undefined, _changes: SaveObj<Record<string, unknown>>) {
    void this.todayRates.refresh();
  }

  protected override toServer(row: Record<string, unknown>): Record<string, unknown> {
    const effectiveFrom = row['effectiveFrom'];
    return {
      purityId: row['purityId'] ?? null,
      sellRatePerGram: row['sellRatePerGram'] ?? null,
      buyRatePerGram: row['buyRatePerGram'] ?? null,
      effectiveFrom: typeof effectiveFrom === 'string' && effectiveFrom !== '' ? effectiveFrom : null,
      allBranches: row['allBranches'] === true,
    };
  }
}
