import { EnvironmentProviders, inject, makeEnvironmentProviders } from '@angular/core';
import {
  CF_DRAFT_SCOPE,
  CF_SCREEN_ACCESS,
  provideCfDataSources,
  provideCfMasterCommands,
  provideCfEntities,
  provideCfReportSources,
  provideCfScreens,
} from '@cf/ui/templates';
import { screenAccess } from '../core/auth/screen-access';
import { SessionService } from '../core/auth/session.service';
import { draftScopeFromToken } from '../core/data/draft-scope';

/**
 * JSON screens (D12): entities, screen configs and data sources by name. Registered app-wide (the
 * template registry is root-level). The JSON files are dynamic imports, so each screen's JSON is its
 * own small lazy chunk; when configs move to the database only these loaders change. Data sources, report
 * sources and commands are lazy too (dynamic imports of their class): the user master's reset-password
 * command alone pulls in MatDialog, which has no business in the initial bundle.
 * Open a screen at /s/{screenId}.
 */
export function provideJsonScreens(): EnvironmentProviders {
  return makeEnvironmentProviders([
    provideCfEntities({
      party: () => import('./masters/party/party.entity.json'),
      rate: () => import('./masters/rate/rate.entity.json'),
      user: () => import('./masters/user/user.entity.json'),
      branch: () => import('./masters/branch/branch.entity.json'),
      purity: () => import('./masters/purity/purity.entity.json'),
      itemCategory: () => import('./masters/item-category/item-category.entity.json'),
      stoneType: () => import('./masters/stone-type/stone-type.entity.json'),
      rateHistoryFilter: () => import('./reports/rate-history/rate-history-filter.entity.json'),
      changeHistory: () => import('./reports/change-history/change-history.entity.json'),
      changeHistoryFilter: () => import('./reports/change-history/change-history-filter.entity.json'),
    }),
    provideCfScreens({
      party: () => import('./masters/party/party.screen.json'),
      rate: () => import('./masters/rate/rate.screen.json'),
      user: () => import('./masters/user/user.screen.json'),
      branch: () => import('./masters/branch/branch.screen.json'),
      purity: () => import('./masters/purity/purity.screen.json'),
      'item-category': () => import('./masters/item-category/item-category.screen.json'),
      'stone-type': () => import('./masters/stone-type/stone-type.screen.json'),
      'rate-history': () => import('./reports/rate-history/rate-history.screen.json'),
      'change-history': () => import('./reports/change-history/change-history.screen.json'),
    }),
    provideCfDataSources({
      party: () => import('./masters/party/party.data-source').then((m) => m.PartyDataSource),
      rate: () => import('./masters/rate/rate.data-source').then((m) => m.RateDataSource),
      user: () => import('./masters/user/user.data-source').then((m) => m.UserDataSource),
      branch: () => import('./masters/branch/branch.data-source').then((m) => m.BranchDataSource),
      purity: () => import('./masters/purity/purity.data-source').then((m) => m.PurityDataSource),
      itemCategory: () => import('./masters/item-category/item-category.data-source').then((m) => m.ItemCategoryDataSource),
      stoneType: () => import('./masters/stone-type/stone-type.data-source').then((m) => m.StoneTypeDataSource),
    }),
    provideCfMasterCommands({
      'user.resetPassword': () => import('./masters/user/user-reset-password.command').then((m) => m.UserResetPasswordCommand),
    }),
    provideCfReportSources({
      rateHistory: () => import('./reports/rate-history/rate-history.report-source').then((m) => m.RateHistoryReportSource),
      changeHistory: () => import('./reports/change-history/change-history.report-source').then((m) => m.ChangeHistoryReportSource),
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
