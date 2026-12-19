---
name: implement
description: Delivers a change in thin, independently-verified vertical slices instead of one large pass, anchored to the active agent-logbook issue. Use for broad refactors, config or infrastructure changes, multi-file migrations, or other work with no fast test seam. After the last slice, prune duplicate driving tests and keep one public-interface contract per behavior.
argument-hint: Issue ID to implement (or the briefing prepare just reported)
---

This file is the loader for the `implement` skill.

Before you use this skill, retrieve its instructions. Call the `com.arcmantle.shipyard/agent-logbook` MCP tool `run_code_read` with:

```json
{
  "project": "<registered project name or current folder path>",
  "code": "return await logbook.instructions.retrieve({ key: \"skill/implement\" });"
}
```

The result is JSON with `ok: true` and either `value` (`version` and `body` as Markdown) or `file.path` when the document is large. If `ok` is `false`, `error` tells why. Read the whole Markdown, or the whole file, before you use this skill.

Only if the MCP server is not available, run `alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/implement"}]}}'` instead (small text is in `results[0].result.text`; a large file is at `results[0].result.file.path`).

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that the result names. Do not read other local files to retrieve these instructions.

If neither way works, or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
