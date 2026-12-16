import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { CfKeyHint } from '@cf/ui/actions';
import { describe, expect, it } from 'vitest';
import { CfAppShell, CfRailItem } from './app-shell/app-shell';
import { CfStatusBar } from './status-bar/status-bar';

const MODULES: CfRailItem[] = [
  { id: 'sales', icon: 'point_of_sale', label: 'NAV_SALES' },
  { id: 'stock', icon: 'inventory_2', label: 'NAV_STOCK' },
];

@Component({
  imports: [CfAppShell, CfStatusBar],
  template: `
    <cf-app-shell brand="APP" [railItems]="modules" [(activeItem)]="active">
      <span cfShellContext class="ctx">Branch</span>
      <span cfShellEnd class="end">Rates</span>
      <p class="screen">Screen</p>
      <cf-status-bar cfShellStatus [keys]="keys()" [status]="status()" />
    </cf-app-shell>`,
})
class Host {
  readonly modules = MODULES;
  readonly active = signal<string | null>('sales');
  readonly keys = signal<CfKeyHint[]>([]);
  readonly status = signal<string[]>([]);
}

async function setup() {
  const fixture = TestBed.createComponent(Host);
  await fixture.whenStable();
  return { fixture, host: fixture.componentInstance, el: fixture.nativeElement as HTMLElement };
}

describe('cf-app-shell', () => {
  it('projects context, end, screen and status into their places', async () => {
    const { el } = await setup();
    expect(el.querySelector('.cf-topbar .cf-brand')?.textContent?.trim()).toBe('APP');
    expect(el.querySelector('.cf-topbar .ctx')).not.toBeNull();
    expect(el.querySelector('.cf-topbar__end .end')).not.toBeNull();
    expect(el.querySelector('.cf-screen__main .screen')).not.toBeNull();
    expect(el.querySelector('.cf-app-shell__status cf-status-bar')).not.toBeNull();
  });

  it('shows icon-only rail items with labels, marks the active one and reports a click two-way', async () => {
    const { el, host, fixture } = await setup();
    const items = [...el.querySelectorAll<HTMLButtonElement>('.cf-rail__item')];
    expect(items.map((b) => b.getAttribute('aria-label'))).toEqual(['NAV_SALES', 'NAV_STOCK']);
    expect(items[0].classList).toContain('cf-rail__item--on');
    expect(items[0].getAttribute('aria-current')).toBe('page');
    expect(items[1].querySelector('mat-icon')?.textContent?.trim()).toBe('inventory_2');

    items[1].click();
    await fixture.whenStable();
    expect(host.active()).toBe('stock');
    expect(items[1].classList).toContain('cf-rail__item--on');
    expect(items[0].hasAttribute('aria-current')).toBe(false);
  });
});

describe('cf-status-bar', () => {
  it('lists at most 6 keys with their labels, and status texts on the right', async () => {
    const { el, host, fixture } = await setup();
    expect(el.querySelector('.cf-statusbar__right')).toBeNull();
    host.keys.set(Array.from({ length: 8 }, (_, i) => ({ key: `F${i + 1}`, label: `KEY_${i + 1}` })));
    host.status.set(['Draft saved 10:42']);
    await fixture.whenStable();
    const keys = [...el.querySelectorAll('.cf-statusbar__key')];
    expect(keys).toHaveLength(6);
    expect(keys[0].querySelector('kbd')?.textContent).toBe('F1');
    expect(keys[0].textContent).toBe('F1KEY_1');
    expect(el.querySelector('.cf-statusbar__right')?.textContent?.trim()).toBe('Draft saved 10:42');
    expect(el.querySelector('cf-status-bar')?.getAttribute('role')).toBe('status');
  });
});
