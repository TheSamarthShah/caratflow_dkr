import { Injectable, inject, InjectionToken } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { CfDataSource, ScreenConfig } from '@cf/ui/core';
import { describe, expect, it, vi } from 'vitest';
import { CfTemplateRegistry, provideCfDataSources } from './registry';

const GREETING = new InjectionToken<string>('GREETING');

@Injectable()
class LazyItems {
  // Proves the lazily created class still gets the app's providers.
  readonly greeting = inject(GREETING);
}

const master = { kind: 'master', dataSource: 'items' } as unknown as ScreenConfig;

function setup(loader: () => Promise<unknown>) {
  TestBed.configureTestingModule({
    providers: [
      { provide: GREETING, useValue: 'hello' },
      provideCfDataSources({ items: loader as () => Promise<never> }),
    ],
  });
  return TestBed.inject(CfTemplateRegistry);
}

describe('CfTemplateRegistry lazy classes', () => {
  it('downloads a data source only when a screen naming it is prepared, once, with DI', async () => {
    const loader = vi.fn(async () => LazyItems);
    const registry = setup(loader);

    expect(registry.hasDataSource('items')).toBe(true);
    expect(loader).not.toHaveBeenCalled();
    expect(() => registry.dataSource('items')).toThrow(/not loaded yet/);

    await registry.prepare(master);
    await registry.prepare(master);

    expect(loader).toHaveBeenCalledTimes(1);
    const source = registry.dataSource('items') as unknown as LazyItems;
    expect(source.greeting).toBe('hello');
    expect(registry.dataSource('items')).toBe(source as unknown as CfDataSource<Record<string, unknown>>);
  });

  it('tries again after a failed download (offline), instead of keeping the failure', async () => {
    const loader = vi.fn<() => Promise<unknown>>()
      .mockRejectedValueOnce(new Error('chunk failed'))
      .mockResolvedValue(LazyItems);
    const registry = setup(loader);

    await expect(registry.prepare(master)).rejects.toThrow('chunk failed');
    await registry.prepare(master);

    expect(loader).toHaveBeenCalledTimes(2);
    expect(registry.dataSource('items')).toBeInstanceOf(LazyItems);
  });

  it('names an unregistered source in the error', () => {
    const registry = setup(async () => LazyItems);
    expect(() => registry.dataSource('nope')).toThrow(/no data source 'nope' registered/);
  });
});
