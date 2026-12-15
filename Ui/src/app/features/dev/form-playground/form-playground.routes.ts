import { Routes } from '@angular/router';
import { provideCfLookupSource } from '@cf/ui/core';
import { FakePartyLookupSource } from './fake-party-lookup.source';
import { FormPlayground } from './form-playground';
import { SalePlayground } from './sale-playground';

/**
 * Loaded lazily (loadChildren), so the fake source and its data stay in the dev chunk.
 * Route-level providers: the FAKE lookup source exists only under this route. cf-lookup finds it
 * through the injector tree; the real app source (registered app-wide later) is unaffected.
 */
export const FORM_PLAYGROUND_ROUTES: Routes = [
  { path: '', component: SalePlayground, providers: [provideCfLookupSource(FakePartyLookupSource)] },
];

export const TAG_PLAYGROUND_ROUTES: Routes = [
  {
    path: '',
    component: FormPlayground,
    providers: [provideCfLookupSource(FakePartyLookupSource)],
  },
];
