import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { CfConfirm } from '@cf/ui/templates';
import { beforeEach, expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { SalesApi } from '../sales-api';
import { HeldBills } from './held-bills';

const drafts = vi.fn();
const deleteDraft = vi.fn();
const ask = vi.fn();
const close = vi.fn();
const row = (id: number, custName: string | null) =>
  ({ id, rowVersion: id * 10, custName, custPhone: null, items: 2, netPayable: 1000, updatedAt: '2026-12-21T05:00:00Z', updatedBy: 'asha' });

beforeEach(() => {
  for (const f of [drafts, deleteDraft, ask, close]) f.mockReset();
  drafts.mockResolvedValue({ rows: [row(1, 'Asha'), row(2, null)], total: 2 });
});

async function render(currentId: number | null = null) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(),
      { provide: SalesApi, useValue: { drafts, deleteDraft } },
      { provide: CfConfirm, useValue: { ask } },
      { provide: MatDialogRef, useValue: { close } },
      { provide: MAT_DIALOG_DATA, useValue: { currentId, canDelete: true } },
    ],
  });
  const fixture = TestBed.createComponent(HeldBills);
  const settle = async () => {
    for (let i = 0; i < 3; i++) {
      await new Promise((r) => setTimeout(r));
      await fixture.whenStable();
    }
  };
  await settle();
  const press = async (key: string, init: KeyboardEventInit = {}) => {
    document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init }));
    await settle();
  };
  return { fixture, press };
}

it('opens the bill under the cursor with Enter', async () => {
  const { press } = await render();
  await press('ArrowDown');
  await press('Enter');
  expect(close).toHaveBeenCalledWith(2);
});

it('asks before it deletes, sends the rowVersion and reloads', async () => {
  const { press } = await render();
  ask.mockResolvedValue(false);
  await press('Delete', { ctrlKey: true });
  expect(ask).toHaveBeenCalledOnce();
  expect(deleteDraft).not.toHaveBeenCalled();

  ask.mockResolvedValue(true);
  await press('Delete', { ctrlKey: true });
  expect(deleteDraft).toHaveBeenCalledExactlyOnceWith(1, 10);
  expect(drafts).toHaveBeenCalledTimes(2);
});

it('does not delete the bill that is open behind the dialog', async () => {
  const { press, fixture } = await render(1);
  await press('Delete', { ctrlKey: true });
  expect(ask).not.toHaveBeenCalled();
  expect(fixture.componentInstance.error()).toBe('HELD_IS_OPEN');
});
