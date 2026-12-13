---
name: implement
description: Delivers a change in thin, independently-verified vertical slices instead of one large pass, anchored to the active agent-logbook issue. Use for broad refactors, config or infrastructure changes, multi-file migrations, or other work with no fast test seam. After the last slice, prune duplicate driving tests and keep one public-interface contract per behavior.
argument-hint: Issue ID to implement (or the briefing prepare just reported)
---

This file is the loader for the `implement` skill.

Before you use this skill, call the agent-logbook MCP tool `instruction_retrieve` with these arguments:

```json
{
  "key": "skill/implement"
}
```

The first text block contains JSON metadata. A small document is the second text block, as Markdown. A large document is a file: the metadata has `file.path`. Read the whole Markdown, or the whole file, before you use this skill.

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that `instruction_retrieve` names. Do not use shell commands or other local files to retrieve these instructions.

If the tool is unavailable or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
