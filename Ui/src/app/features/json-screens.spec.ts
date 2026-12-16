import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { CfTemplateRegistry, resolveScreen } from '@cf/ui/templates';
import { describe, expect, it } from 'vitest';
import { provideJsonScreens } from './json-screens.providers';

/**
 * Every registered JSON screen config resolves and validates (D12): a typo in a .json file ("partyCod")
 * fails `ng test` here, through the same path cf-screen-host takes, instead of at the counter.
 * New screens are covered automatically: the list comes from the registry.
 */
describe('JSON screen configs', () => {
  it('all resolve without errors', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideJsonScreens()] });
    const registry = TestBed.inject(CfTemplateRegistry);
    const ids = registry.screenIds();
    expect(ids.length).toBeGreaterThan(0);

    for (const id of ids) {
      const resolved = await resolveScreen(registry, id);
      expect({ id, errors: resolved.kind === 'invalid' ? resolved.errors : [] }).toEqual({ id, errors: [] });
    }
  });
});
