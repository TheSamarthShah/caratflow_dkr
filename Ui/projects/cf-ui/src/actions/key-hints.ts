import { ScreenAction } from './screen-action';

/** One entry of a status bar: the key as the user presses it ('F10', 'Ctrl+Ins') and a text key. */
export interface CfKeyHint {
  key: string;
  label: string;
}

/**
 * Status-bar entries built FROM the action registry, so a key shown is a key that works
 * (docs/design-system StatusBar). Pass `ids` to pick and order them (most-used first, 5–6 of them);
 * without ids every action with a shortcut is listed in registration order.
 * Only enabled actions are listed; each shows its first shortcut as written at registration.
 *
 *   readonly keys = computed(() => keyHints(this.registry.actions(), ['lookup', 'addRow', 'save']));
 */
export function keyHints(actions: readonly ScreenAction[], ids?: readonly string[]): CfKeyHint[] {
  const byId = new Map(actions.map((a) => [a.id, a] as const));
  const picked = ids ? ids.map((id) => byId.get(id)).filter((a): a is ScreenAction => !!a) : actions;
  const hints: CfKeyHint[] = [];
  for (const action of picked) {
    const shortcut = typeof action.shortcut === 'string' ? action.shortcut : action.shortcut?.[0];
    if (shortcut && action.enabled()) hints.push({ key: shortcut, label: action.label });
  }
  return hints;
}
