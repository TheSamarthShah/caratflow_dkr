The app frame every screen sits in: a `cf-shell` top bar with branch, fiscal year and live metal rates, and a 52px nav rail.

**Provides:** the current branch, fiscal year, today's rates (22K, 18K, silver; per 10 g, silver per kg), the user and counter, and the module list.

- **Rates are always visible** (`cf-rate` on `cf-gold-soft`, figures in `cf-gold`). Clicking a rate opens the rate screen. If today's rate isn't set yet, show the chip in `cf-error-soft` saying "Set today's rate"; billing must not silently use yesterday's rate.
- **Branch and FY are buttons.** Switching either asks to save or discard open work first.
- **The rail shows icons only,** each with a tooltip and an `aria-label`. The active module gets `cf-rail__item--on` (a gold inner bar).
- **Height is `cf-topbar-height`.** The bar never scrolls away.
- **Don't** put screen actions in the top bar. They belong in the screen bar of each template.
