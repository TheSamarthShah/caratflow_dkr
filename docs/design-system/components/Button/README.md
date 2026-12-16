Buttons trigger ScreenActions. Every button also has a keyboard shortcut, shown in a `cf-kbd` inside it.

**Variants:**
- `cf-btn--primary`: the single main action of a screen (Save). Exactly one per screen bar.
- `cf-btn--secondary`: other actions (Print, Hold, Export, Cancel).
- `cf-btn--ghost`: low-weight actions inside panels (Add line, Read scale).
- `cf-btn--danger`: destructive and irreversible (Cancel bill); always with a confirm dialog.
- `cf-btn--icon`: row actions and field suffixes; needs an `aria-label` and tooltip.

**Rules:**
- Height `cf-control-height`, label in sentence case, icon at 16px before the label.
- A button calls `registry.run(id)`: the same path as its shortcut and as an AI agent.
- Disabled buttons explain why in a tooltip ("Nothing to save").
