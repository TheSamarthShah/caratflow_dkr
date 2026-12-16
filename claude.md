## Delegating to Codex
For mechanical tasks (boilerplate, renames, tests from a clear spec, repetitive edits),
delegate with `codex exec` in its sandboxed workspace-write mode. Rules:
- Commit first. One delegation = one small task.
- The prompt names the EXACT files Codex may change and the acceptance check
  (e.g. "ng test passes"). It includes everything Codex needs: it has no memory of our work.
- Codex never changes: AGENTS.md, CLAUDE.md, docs/**, applied migrations under
  Database/Client/Scripts or Database/Control/Scripts, security code (client isolation, auth, audit), money/weight rounding.
- After it finishes: run `git diff --stat`, reject any file outside the allowed list
  (git checkout -- <file>), review the diff yourself, run the tests.
- Planning, architecture, debugging, security and final review stay with you.
@AGENTS.md