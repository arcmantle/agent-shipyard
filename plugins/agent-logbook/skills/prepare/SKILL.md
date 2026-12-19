---
name: prepare
description: Given whatever the user provides — an ID, a topic, a description, a rough pointer — find all the surrounding tracker context and codebase context relevant to it, then stop for a conversation fork. Widens a single issue, story, or ADR out to its whole owning initiative instead of reporting on just that one entity. Does not narrow to one issue, change any status, or name what to do next. Use at the start of a work session to gather what forked conversations need without growing the session that will run them.
argument-hint: An ID, a topic, or a description of what to look into
---

This file is the loader for the `prepare` skill.

Before you use this skill, retrieve its instructions. Call the `com.arcmantle.shipyard/agent-logbook` MCP tool `run_code_read` with:

```json
{
  "project": "<registered project name or current folder path>",
  "code": "return await logbook.instructions.retrieve({ key: \"skill/prepare\" });"
}
```

The result is JSON with `ok: true` and either `value` (`version` and `body` as Markdown) or `file.path` when the document is large. If `ok` is `false`, `error` tells why. Read the whole Markdown, or the whole file, before you use this skill.

Only if the MCP server is not available, run `alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/prepare"}]}}'` instead (small text is in `results[0].result.text`; a large file is at `results[0].result.file.path`).

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that the result names. Do not read other local files to retrieve these instructions.

If neither way works, or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
