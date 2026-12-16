import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked, viewChild } from '@angular/core';
import { CF_ERROR_LOGGER, EntityDef, MasterScreenConfig, ReportScreenConfig } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfTextPipe } from '@cf/ui/text';
import { CfMasterScreen } from '../master-screen/cf-master-screen';
import { CfTemplateRegistry } from '../registry';
import { CfReportScreen } from '../report-screen/cf-report-screen';
import { CfDirtyAware } from '../unsaved-changes';
import { entityNamesOf, validateEntity, validateScreenConfig } from '../validate-screen-config';

type HostState =
  | { kind: 'loading' }
  | { kind: 'invalid'; errors: string[] }
  | { kind: 'master'; config: MasterScreenConfig; entity: EntityDef }
  | { kind: 'report'; config: ReportScreenConfig; filterEntity: EntityDef; entity: EntityDef };

/**
 * Route component for JSON screens: `{ path: 's/:screenId', component: CfScreenHost,
 * canDeactivate: [cfUnsavedChangesGuard] }` with `withComponentInputBinding()`, so the route
 * parameter arrives as the `screenId` input (no @angular/router import in the library).
 *
 * Loads the config and its entities, VALIDATES them (they are JSON, later from the database), then
 * renders the master or report template. An invalid config shows its errors instead of half a screen.
 */
@Component({
  selector: 'cf-screen-host',
  imports: [CfMasterScreen, CfReportScreen, CfBanner, CfTextPipe],
  templateUrl: './cf-screen-host.html',
  styleUrl: './cf-screen-host.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfScreenHost implements CfDirtyAware {
  readonly screenId = input.required<string>();

  private readonly templates = inject(CfTemplateRegistry);
  private readonly logError = inject(CF_ERROR_LOGGER);
  protected readonly state = signal<HostState>({ kind: 'loading' });
  private readonly master = viewChild(CfMasterScreen);
  private loadToken = 0;

  constructor() {
    effect(() => {
      const id = this.screenId();
      untracked(() => void this.load(id));
    });
  }

  hasUnsavedChanges(): boolean {
    return this.master()?.hasUnsavedChanges() ?? false;
  }

  private async load(id: string): Promise<void> {
    const token = ++this.loadToken;
    this.state.set({ kind: 'loading' });
    try {
      const next = await this.resolve(id);
      if (token !== this.loadToken) return; // the user already moved to another screen
      if (next.kind === 'invalid') this.logError(new Error(next.errors.join('\n')), `cf-screen-host: invalid screen '${id}'`);
      this.state.set(next);
    } catch (error) {
      if (token !== this.loadToken) return;
      this.logError(error, `cf-screen-host: loading '${id}'`);
      this.state.set({ kind: 'invalid', errors: [String(error)] });
    }
  }

  private async resolve(id: string): Promise<HostState> {
    const raw = await this.templates.screen(id);
    if (raw === undefined) return { kind: 'invalid', errors: [`screen "${id}" is not registered (provideCfScreens)`] };

    const names = entityNamesOf(raw);
    const loaded = await Promise.all(names.map((n) => this.templates.entity(n)));
    const entities: Record<string, EntityDef | undefined> = {};
    const errors: string[] = [];
    names.forEach((n, i) => {
      entities[n] = loaded[i];
      if (loaded[i]) errors.push(...validateEntity(loaded[i], n));
    });

    const result = validateScreenConfig(raw, {
      entities,
      hasDataSource: (n) => this.templates.hasDataSource(n),
      hasReportSource: (n) => this.templates.hasReportSource(n),
    });
    if (!result.ok || errors.length) return { kind: 'invalid', errors: [...errors, ...result.errors] };
    if (result.config.id !== id) return { kind: 'invalid', errors: [`id: "${result.config.id}" is registered as "${id}"`] };

    const config = result.config;
    return config.kind === 'master'
      ? { kind: 'master', config, entity: entities[config.entity]! }
      : { kind: 'report', config, filterEntity: entities[config.filterEntity]!, entity: entities[config.entity]! };
  }
}
