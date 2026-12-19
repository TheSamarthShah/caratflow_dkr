import { InjectionToken } from '@angular/core';
import { Access, EntityDef, FieldDef, MasterActionId, Mode, minAccess } from '@cf/ui/core';

/**
 * What the current user may do on one JSON screen. The APP decides it (roles, licences, …); the template only
 * applies it. It narrows, never widens: actions are intersected with the config's, field caps only lower access.
 * This is convenience for the user. The server must refuse the same things on its own.
 */
export interface CfScreenAccess {
  /** Allowed master actions. Omitted: no limit beyond the config. Without 'save' and 'saveNew' the form is read-only. */
  actions?: readonly MasterActionId[];
  /** Allowed command ids (MasterScreenConfig.commands). Omitted: every configured command. */
  commands?: readonly string[];
  /** Field name → the most this user gets ('read' or 'hidden'). */
  fields?: Readonly<Record<string, Access>>;
}

/**
 * The app's policy: screen id → access. A function, so it can read signals (the signed-in user's permissions):
 * the template calls it inside a `computed`, so a change of user or role re-applies it.
 */
export const CF_SCREEN_ACCESS = new InjectionToken<(screenId: string) => CfScreenAccess>('CF_SCREEN_ACCESS', {
  providedIn: 'root',
  factory: () => () => ({}),
});

const MODES: readonly Mode[] = ['Add', 'Edit', 'Copy', 'Detail'];

/**
 * The entity with the access caps folded into each field's `modes` caps. `modes` (not `access`) because the
 * field-state precedence always applies a mode cap, while a rule's `then.access` replaces `access`: a rule must
 * never lift a permission cap. So field state still comes only from `resolveFieldState`; nothing re-checks
 * permissions in components. `readOnly` caps every field at 'read'.
 */
export function capEntityAccess(entity: EntityDef, fields: CfScreenAccess['fields'], readOnly: boolean): EntityDef {
  if (!readOnly && (!fields || Object.keys(fields).length === 0)) return entity;
  return {
    ...entity,
    fields: entity.fields.map((def) => {
      const given = fields?.[def.name];
      const cap = readOnly ? minAccess(given ?? 'read', 'read') : given;
      return cap === undefined ? def : withModeCap(def, cap);
    }),
  };
}

function withModeCap(def: FieldDef, cap: Access): FieldDef {
  const modes: Partial<Record<Mode, Access>> = {};
  for (const mode of MODES) modes[mode] = minAccess(def.modes?.[mode] ?? 'edit', cap);
  return { ...def, modes };
}
