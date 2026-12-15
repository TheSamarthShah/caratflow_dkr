One labelled value in a form: label above, a 32px control, then an optional hint or error line. Rendered by `cf-form` for every `FieldDef`.

**Provides:** a `FieldDef` (label, type, scale, required) and a `FieldState` (editable / read-only / hidden, and why).

**States, combinable:**
- **Editable:** `cf-surface`, `cf-line-strong` border; focus shows a `cf-primary` border plus ring.
- **Read-only** (`cf-field--readonly`): no border, `cf-surface-sunken`, semibold value. Use it for every field the user can't type in, *including* the primary key in Edit mode and lookup-filled fields. **Never** show a read-only value inside a normal bordered input.
- **Calculated:** read-only plus the `function` icon. The tooltip shows the formula in words ("Gross − stone").
- **Changed** (`cf-field--dirty`): `cf-dirty-bg` behind the control; the hint shows the old value. Edit mode only.
- **Invalid** (`cf-field--error`): `cf-error` border plus a one-line message in `cf-caption` with the `error` icon. Show it after the field is touched or a save is attempted, never on a fresh form.
- **Machine-filled** (`cf-field--machine`): `cf-ai-marker` bar plus the `cf-confirm` chip naming the source (Scale, AI, Barcode). Enter or a click confirms and removes both.

**Rules:**
- A required field shows a `cf-req` asterisk after the label.
- Hints are short, and only for things a clerk might not know ("10 digits", "KYC rule: bill crosses ₹2,00,000").
- Width comes from the layout's column span, never from the label length.
