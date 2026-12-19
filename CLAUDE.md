# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

`AGENTS.md` is the authoritative standards document; `AGENTS-WORKING-PREFERENCES.md` records how the
maintainer wants to be worked with. Both are imported below, so this file never restates them and cannot
drift from them. Add Claude-specific instructions here, under the imports — never a second copy of a rule
that already lives in `AGENTS.md`.

@AGENTS.md
@AGENTS-WORKING-PREFERENCES.md

## Ask for the vDSM's host name

Claude's own safety rules narrow AGENTS.md §13 for Claude: it may type the disposable account's password, on ADWH's
sign-in page as on DSM's own (desktop, Package Center), only on a test host the maintainer has named in the current
conversation. `.local/vdsm.env`, memory and this file do not count.

- **Ask the maintainer for the vDSM's short host name** as soon as the session's work is known to include an
  acceptance through a browser: at session start when it does, otherwise in the message that announces the plan.
  Once per session; never discover the need at the end, and never fall back silently to SSH-only checks.
- Naming the host in the conversation also gives the go, for that session's acceptances on that host, to accept DSM's
  third-party publisher warning, the package's own licence, and Synology's Package Center copyright notice and Terms
  of Use. Any other agreement screen still needs its own go.
- SSH, `sudo`, `synopkg` and `synowebapi` on the vDSM need no name.
