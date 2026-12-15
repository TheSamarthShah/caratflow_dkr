A titled group of fields or a grid: one "part" of a screen. Templates place panels; `cf-form` and `cf-grid` render inside them.

**Provides:** a title, an optional mode badge, the part's jump key (`Alt+n`), and the body content.

**Rules:**
- **Body grid:** `cf-form-grid` with `--cols` set from `FormSection.columns`. Fields span with `cf-span-2` / `cf-span-3` / `cf-span-all`.
- **Focus:** the part that holds focus gets `cf-panel--focused`. Only one at a time.
- **Header height:** a document header panel holds at most 2 rows of fields. Anything more goes into a collapsible "More details" panel or a tab.
- **No nesting:** panels don't nest. Subsections inside a panel use `cf-section-title`.
