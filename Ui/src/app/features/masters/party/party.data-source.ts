import { Injectable } from '@angular/core';
import { MasterApiDataSource } from '../../../core/data/master-api-data-source';

/**
 * Party master data (`/api/parties`). PAN is write-only (D7): the form's `pan` field starts empty, and the
 * server keeps the stored PAN unless a new one is typed, so only a typed value is sent, flagged with
 * `panChanged`. `panLast4` is display-only and never sent back.
 */
@Injectable()
export class PartyDataSource extends MasterApiDataSource {
  protected readonly endpoint = 'parties';

  protected override toServer(row: Record<string, unknown>): Record<string, unknown> {
    const rest = { ...row };
    const pan = rest['pan'];
    delete rest['panLast4']; // display-only
    const typed = typeof pan === 'string' && pan.trim() !== '';
    return { ...rest, pan: typed ? pan : null, panChanged: typed };
  }
}
