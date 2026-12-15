import { Component, effect, signal } from '@angular/core';
import { Decimal, GridDef, GridQuery } from '@cf/ui/core';
import { CfGrid, queryRows } from '@cf/ui/grid';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { TAG_DETAILS_ENTITY, TAG_HEADER_ENTITY } from '../form-playground/tag.entity';

const tags: GridDef = {
  entity: {
    name: 'DEV_GRID_TAGS', rowKey: 'id',
    fields: [
      ...TAG_HEADER_ENTITY.fields,
      ...TAG_DETAILS_ENTITY.fields.map(f => f.name === 'purity' ? { ...f, scale: 2 } : f),
      { name: 'item', label: 'TAG_ITEM', type: 'text' },
    ],
  },
  selection: 'multiple', showRowNumbers: true, rowActions: ['view'],
  paging: { sizes: [25, 50, 100] }, totals: true, editable: false,
  columns: [
    { field: 'tagNo', frozen: 'start' }, { field: 'item' },
    { field: 'purity', summary: 'weightedAvg', summaryWeight: 'netWt' },
    { field: 'grossWt', summary: 'sum' }, { field: 'stoneWt', summary: 'sum' },
    { field: 'netWt', summary: 'sum' }, { field: 'fineWt', summary: 'sum' },
    { field: 'huid' }, { field: 'partyId', frozen: 'end' },
  ],
};

const thousand = Decimal.from(1000)!;
const hundred = Decimal.from(100)!;
function tag(_: unknown, i: number) {
  const id = i + 1;
  const purity = [99.9, 91.6, 75, 58.5][i % 4];
  const gross = Decimal.from(3000 + (i * 7919) % 95000)!.div(thousand)!;
  const stone = Decimal.from((i * 113) % 2100)!.div(thousand)!;
  const net = gross.minus(stone);
  const fine = net.times(Decimal.from(purity)!).div(hundred)!;
  const partyId = i % 50 + 1;
  return {
    id, tagNo: 'T' + String(id).padStart(5, '0'), item: ['Ring', 'Chain', 'Bangle', 'Pendant', 'Studs'][i % 5],
    purity, grossWt: gross.toString(3), stoneWt: stone.toString(3), netWt: net.toString(3),
    fineWt: fine.toString(3), huid: 'HX' + id.toString(36).toUpperCase().padStart(4, '0'),
    partyId, partyName: 'Supplier ' + partyId,
  };
}

@Component({
  selector: 'app-grid-playground',
  imports: [CfGrid, MsgPipe],
  templateUrl: './grid-playground.html',
  styleUrl: './grid-playground.scss',
})
export class GridPlayground {
  readonly client = tags;
  readonly server: GridDef = { ...tags, data: 'server' };
  readonly clientRows = Array.from({ length: 500 }, tag);
  readonly query = signal<GridQuery>({ sort: [], filters: {}, match: 'all', page: { index: 0, size: 25 } });
  readonly result = signal<{ rows: readonly ReturnType<typeof tag>[]; total: number }>({ rows: [], total: 0 });
  readonly loading = signal(true);
  readonly activated = signal('');

  constructor() {
    let source: ReturnType<typeof tag>[] | undefined;
    // Signal effects clean up the pending request on query changes and when the route is destroyed.
    effect(onCleanup => {
      const query = this.query();
      this.loading.set(true);
      const timer = setTimeout(() => {
        source ??= Array.from({ length: 20000 }, tag);
        this.result.set(queryRows(source, this.server, query));
        this.loading.set(false);
      }, 300);
      onCleanup(() => clearTimeout(timer));
    });
  }
}
