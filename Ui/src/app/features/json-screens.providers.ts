import { EnvironmentProviders, inject, makeEnvironmentProviders } from '@angular/core';
import {
  CF_DRAFT_SCOPE,
  CF_SCREEN_ACCESS,
  provideCfDataSources,
  provideCfEntities,
  provideCfReportSources,
  provideCfScreens,
} from '@cf/ui/templates';
import { screenAccess } from '../core/auth/screen-access';
import { SessionService } from '../core/auth/session.service';
import { draftScopeFromToken } from '../core/data/draft-scope';
import { PartyDataSource } from './masters/party/party.data-source';
import { RateDataSource } from './masters/rate/rate.data-source';
import { RateHistoryReportSource } from './reports/rate-history/rate-history.report-source';

/**
 * JSON screens (D12): entities, screen configs and data sources by name. Registered app-wide (the
 * template registry is root-level). The JSON files are dynamic imports, so each screen's JSON is its
 * own small lazy chunk; when configs move to the database only these loaders change.
 * Open a screen at /s/{screenId}.
 */
export function provideJsonScreens(): EnvironmentProviders {
  return makeEnvironmentProviders([
    provideCfEntities({
      party: () => import('./masters/party/party.entity.json'),
      rate: () => import('./masters/rate/rate.entity.json'),
      rateHistoryFilter: () => import('./reports/rate-history/rate-history-filter.entity.json'),
    }),
    provideCfScreens({
      party: () => import('./masters/party/party.screen.json'),
      rate: () => import('./masters/rate/rate.screen.json'),
      'rate-history': () => import('./reports/rate-history/rate-history.screen.json'),
    }),
    provideCfDataSources({
      party: PartyDataSource,
      rate: RateDataSource,
    }),
    provideCfReportSources({
      rateHistory: RateHistoryReportSource,
    }),
    // Drafts belong to one user of one client (two cashiers on one PC never see each other's work).
    {
      provide: CF_DRAFT_SCOPE,
      useFactory: () => {
        const session = inject(SessionService);
        return () => draftScopeFromToken(session.accessToken());
      },
    },
    // Role-based UI: hide actions and lock fields the user may not use (the API refuses them anyway).
    {
      provide: CF_SCREEN_ACCESS,
      useFactory: () => {
        const session = inject(SessionService);
        return (screenId: string) => screenAccess(screenId, (p) => session.can(p));
      },
    },
  ]);
}
