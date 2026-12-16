import { EnvironmentProviders, makeEnvironmentProviders } from '@angular/core';
import { CF_DRAFT_SCOPE, provideCfDataSources, provideCfEntities, provideCfScreens } from '@cf/ui/templates';
import { currentDraftScope } from '../../core/data/draft-scope';
import { PartyDataSource } from './party/party.data-source';

/**
 * JSON screens (D12): entities, screen configs and data sources by name. Registered app-wide (the
 * template registry is root-level). The JSON files are dynamic imports, so each screen's JSON is its
 * own small lazy chunk; when configs move to the database only these loaders change.
 * Open a screen at /s/{screenId}.
 */
export function provideMasterScreens(): EnvironmentProviders {
  return makeEnvironmentProviders([
    provideCfEntities({
      party: () => import('./party/party.entity.json'),
    }),
    provideCfScreens({
      party: () => import('./party/party.screen.json'),
    }),
    provideCfDataSources({
      party: PartyDataSource,
    }),
    // Drafts belong to one user of one client (two cashiers on one PC never see each other's work).
    { provide: CF_DRAFT_SCOPE, useValue: currentDraftScope },
  ]);
}
