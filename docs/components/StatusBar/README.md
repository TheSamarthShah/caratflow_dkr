A thin bar at the bottom of every screen listing the keys that work in the focused part, plus save state on the right.

**Provides:** an ordered list of `{ key, label }` from the focused part's registered ScreenActions, and a right-side status text.

- **Show 5–6 entries,** most-used first. Update them when focus moves between parts (header, lines, totals).
- **Right side:** "Draft saved 10:42", "1 unsaved change" or "Ran in 0.4 s". Only quiet, factual state.
- **Built from the action registry, never hand-written,** so a key shown here always works.
