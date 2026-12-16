import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { GridDef } from '@cf/ui/core';
import { CfGrid } from '@cf/ui/grid';
import { describe, expect, it } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';

describe('HuidEditor in a grid cell', () => {
  it('starts with a scanned HUID, cleaned like typing (uppercase, no separators)', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideCfUi()] });
    const def: GridDef = {
      entity: { name: 'tags', rowKey: 'id', fields: [{ name: 'huid', type: 'huid', label: 'HUID' }] },
      columns: [{ field: 'huid', editable: true }], editable: true, paging: false, allowAdd: false,
    };
    const f = TestBed.createComponent(CfGrid);
    document.body.appendChild(f.nativeElement);
    f.componentRef.setInput('mode', 'Edit');
    f.componentRef.setInput('rows', [{ id: 1, huid: null }]);
    f.componentRef.setInput('def', def);
    f.detectChanges();
    await f.whenStable();
    f.componentInstance.focusCell(1, 'huid');
    for (const key of [...'ab-12c3']) {
      document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
    }
    f.detectChanges();
    await f.whenStable();
    expect(f.componentInstance.rows()[0]['huid']).toBe('AB12C3');
  });
});
