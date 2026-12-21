How the screen talks back: one error summary per screen, a restore banner for local drafts, and a toast for undoable actions.

**Error summary** (`cf-banner--error`):
- A title counts the problems ("2 problems stop this bill from saving"). Each item is "Part · Field: message" and is a link: Enter or a click jumps to the field or cell.
- It shows only after a save attempt, and lists client and server errors from every part.

**Draft banner** (`cf-banner--info`):
- Shows when an unsaved local draft exists for this screen, with its time, line count and amount.
- Restore is primary, Discard secondary.

**Toast** (`cf-toast`):
- Bottom-centre on `cf-shell`, for undoable actions ("Line 2 deleted · Undo Ctrl+Z"). It disappears after 4 s.
- Success messages don't need a toast: the status bar says "Saved".
- `cf-toast--error`: a failure that no part of the screen shows, such as a list that could not be loaded. It stays until it is closed and never takes the focus.

**Don't** use dialogs for validation, or toasts for errors the screen can show itself: those go under their field or into the error summary.
