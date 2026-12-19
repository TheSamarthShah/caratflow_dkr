import { EntityDef, MasterScreenConfig, ReportScreenConfig } from '@cf/ui/core';
import { CfTemplateRegistry } from './registry';
import { entityNamesOf, validateEntity, validateScreenConfig } from './validate-screen-config';

export type ResolvedScreen =
  | { kind: 'invalid'; errors: string[] }
  | { kind: 'master'; config: MasterScreenConfig; entity: EntityDef }
  | { kind: 'report'; config: ReportScreenConfig; filterEntity: EntityDef; entity: EntityDef };

/**
 * Loads a screen config and the entities it names, and validates all of it. cf-screen-host renders the
 * result; the app's spec runs it for every registered screen, so a broken JSON file fails `ng test`
 * through exactly the path the real screen takes.
 */
export async function resolveScreen(registry: CfTemplateRegistry, id: string): Promise<ResolvedScreen> {
  const raw = await registry.screen(id);
  if (raw === undefined) return { kind: 'invalid', errors: [`screen "${id}" is not registered (provideCfScreens)`] };

  const names = entityNamesOf(raw);
  const loaded = await Promise.all(names.map((n) => registry.entity(n)));
  const entities: Record<string, EntityDef | undefined> = {};
  const errors: string[] = [];
  names.forEach((n, i) => {
    entities[n] = loaded[i];
    if (loaded[i]) errors.push(...validateEntity(loaded[i], n));
  });

  const result = validateScreenConfig(raw, {
    entities,
    hasDataSource: (n) => registry.hasDataSource(n),
    hasReportSource: (n) => registry.hasReportSource(n),
    hasCommand: (n) => registry.hasCommand(n),
  });
  if (!result.ok || errors.length) return { kind: 'invalid', errors: [...errors, ...result.errors] };
  if (result.config.id !== id) return { kind: 'invalid', errors: [`id: "${result.config.id}" is registered as "${id}"`] };

  const config = result.config;
  // Download the screen's data source / report source and commands now, before it renders (lazy chunks).
  await registry.prepare(config);
  return config.kind === 'master'
    ? { kind: 'master', config, entity: entities[config.entity]! }
    : { kind: 'report', config, filterEntity: entities[config.filterEntity]!, entity: entities[config.entity]! };
}
